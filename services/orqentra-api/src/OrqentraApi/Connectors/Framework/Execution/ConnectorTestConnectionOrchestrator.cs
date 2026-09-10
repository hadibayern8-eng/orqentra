using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// THE generic test-connection flow, and the ONLY place ordinary runtime verification is written.
///
/// This exists for the same reason the eligibility gate does. "Every connector author should
/// remember to call TryMarkConfigurationVerifiedAsync after a successful test" is a convention, and
/// a convention cannot be enforced by a compiler: connector #2 forgets, its configuration never
/// becomes verified, and it is permanently blocked for discovery, sync and backfill with nothing in
/// the build failing. Here the source implements only its own network semantics and verification
/// happens whether or not its author thought about it.
///
/// THE ORDER IS THE SAFETY PROPERTY:
///
///   1. resolve the DESIRED configuration          ← ONE ownership row read
///   2. capture the verification candidate         ← BEFORE any network call
///   3. run the source test                        ← slow, external, and racy by nature
///   4. compare-and-set the CAPTURED epoch         ← exactly once, never re-read
///
/// Step 2 before step 3 is the whole design. The forbidden alternative — test, then read the
/// connector, then certify what is current — certifies a configuration nobody tested.
///
/// THE GATE CANNOT SEE A LATER MARKER, AND IS NOT SUPPOSED TO. Step 1 read one row version. If a
/// secret mutation claims the marker after that read, this orchestrator has no way to know, and
/// deliberately does not look: another read would only move the race, not close it, and would
/// reintroduce the two-row-version hazard the eligibility foundation exists to remove. THE POST-TEST
/// COMPARE-AND-SET IS THE FENCE. It sees the row as it actually is at write time and refuses, which
/// is why a marker arriving mid-test produces a rejected verification rather than a false one.
///
/// A REJECTED VERIFICATION IS NEVER RETRIED. Stale means the epoch that was tested is gone; the
/// newer epoch has not been tested and must not inherit the result. There is no retry loop, no
/// "read latest and try again", and no second CAS on any path.
///
/// NOT LIVE IN THIS SLICE. Nothing in production resolves this orchestrator: the Odoo adapter still
/// routes test-connection through <c>IOdooConnectorService.TestConnectionAsync</c>. It is registered
/// so composition and lifetimes are proven now, and exercised only by tests. HTTP behaviour is
/// unchanged.
/// </summary>
public interface IConnectorTestConnectionOrchestrator<TConfiguration>
    where TConfiguration : class
{
    Task<ConnectorTestConnectionOutcome> TestAsync(
        ConnectorExecutionContext context,
        CancellationToken ct = default);
}

/// <summary>
/// Scoped and stateless. Closed over one configuration type and composing its own tester, exactly
/// as the eligibility gate composes its own builder — a consumer that could pass a tester in could
/// also call it directly and decide for itself what the result proved.
/// </summary>
public sealed class ConnectorTestConnectionOrchestrator<TConfiguration>(
    IConnectorExecutionEligibilityService<TConfiguration> eligibility,
    IConnectorConnectionTester<TConfiguration> tester,
    IConnectorConfigurationRepository configuration)
    : IConnectorTestConnectionOrchestrator<TConfiguration>
    where TConfiguration : class
{
    public async Task<ConnectorTestConnectionOutcome> TestAsync(
        ConnectorExecutionContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // ── 1. THE ONE READ, through the generic invariant ────────────────────
        // Desired, not operational: an unverified configuration is exactly what a test exists to
        // certify. The fence, schema matching and credential validity still apply.
        var resolution = await eligibility.ResolveDesiredForVerificationAsync(context, ct);

        if (!resolution.IsEligible)
        {
            // Blocked by STATE. The tester is never invoked, so no credential is read and no
            // external call is made for a connector that may not be tested.
            return ConnectorTestConnectionOutcome.EligibilityBlocked(
                resolution.BlockedReason, resolution.Reason);
        }

        // ── THE COMPOSED TESTER MUST MATCH THE ROW'S ADAPTER ──────────────────
        // Exact ordinal: no trim, no case-fold, no alias. This is the same identity rule the
        // eligibility gate already applies to the runtime builder, so persisted source_system,
        // builder and tester form ONE chain rather than two agreements that happen to hold.
        //
        // The identity compared here is the PERSISTED one, carried on the resolution from the single
        // ownership row — not re-read, not taken from a request, and not inferred from
        // TConfiguration, which a miswired registration would get wrong in exactly the same way.
        //
        // Since the tester arrives by construction, a mismatch means the wrong closed generic was
        // resolved for this connector: a composition fault, not a connector state. It therefore
        // throws rather than inventing a blocked reason that would need a wire value it must never
        // have. Nothing is live, so this reaches no HTTP response.
        if (!string.Equals(tester.SourceSystem, resolution.SourceSystem, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"A connection tester for source system '{tester.SourceSystem}' was used for a " +
                $"connector whose persisted source system is '{resolution.SourceSystem}'.");
        }

        // ── 2. CAPTURE BEFORE THE NETWORK CALL ────────────────────────────────
        // From the SAME resolution that produced the configuration about to be tested. Null here is
        // a legitimate, common outcome — every source-managed fallback — not an error.
        var candidate = ConnectorVerificationCandidate.TryCreate(context, resolution);

        // ── 3. THE REAL SOURCE TEST ───────────────────────────────────────────
        var test = await tester.TestAsync(context, resolution.Configuration!, ct);

        if (!test.Succeeded)
        {
            // A failed test certifies nothing and ERASES nothing: an older verified revision is
            // historical state, and nulling it on a transient network failure would be an
            // unrecoverable one-way loss.
            return ConnectorTestConnectionOutcome.FromSourceResult(
                ConnectorTestConnectionStatus.SourceTestFailed, test, testedRevision: 0);
        }

        if (candidate is null)
        {
            // Succeeded against a source-managed fallback. There is no epoch to certify, and
            // certifying one would be an ownership transition — which belongs to one separately
            // gated route, not to whoever pressed Test.
            return ConnectorTestConnectionOutcome.FromSourceResult(
                ConnectorTestConnectionStatus.SucceededWithoutVerification, test, testedRevision: 0);
        }

        // ── 4. EXACTLY ONE COMPARE-AND-SET, ON THE CAPTURED VALUES ────────────
        // No read happens between the tester returning and this write. The arguments are the ones
        // captured at step 2; the database decides whether they are still true.
        var verification = await configuration.TryMarkConfigurationVerifiedAsync(
            candidate.OrganizationId,
            candidate.ConnectorId,
            candidate.ConfigurationRevision,
            candidate.ConfigurationSchemaVersion,
            ct);

        // Whatever comes back is final. Every non-success branch DISCARDS the result.
        return verification.Status switch
        {
            ConnectorVerificationWriteStatus.Success =>
                ConnectorTestConnectionOutcome.FromSourceResult(
                    ConnectorTestConnectionStatus.Verified, test,
                    candidate.ConfigurationRevision,
                    verifiedRevision: candidate.ConfigurationRevision),

            ConnectorVerificationWriteStatus.VerificationStale =>
                ConnectorTestConnectionOutcome.FromSourceResult(
                    ConnectorTestConnectionStatus.VerificationStale, test,
                    candidate.ConfigurationRevision),

            ConnectorVerificationWriteStatus.SecretMutationInProgress =>
                ConnectorTestConnectionOutcome.FromSourceResult(
                    ConnectorTestConnectionStatus.VerificationBlockedByMutation, test,
                    candidate.ConfigurationRevision),

            _ => ConnectorTestConnectionOutcome.FromSourceResult(
                    ConnectorTestConnectionStatus.VerificationConnectorMissing, test,
                    candidate.ConfigurationRevision),
        };
    }
}
