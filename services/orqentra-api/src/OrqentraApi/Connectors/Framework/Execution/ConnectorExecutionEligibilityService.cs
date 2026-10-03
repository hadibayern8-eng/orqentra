using OrqentraApi.Connectors.Framework.EventTypeFence;
using Microsoft.Extensions.Configuration;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Secrets;

using OrqentraApi.Connectors.Framework.EventTypeCoverage;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// THE generic execution invariant, enforced in ONE place for every source system.
///
/// This exists because "every source provider should call the shared eligibility helper" is a
/// convention, and a convention cannot be enforced by a compiler. A provider that simply forgot to
/// call it would compile, pass its own tests, and execute a connector mid-secret-mutation or on an
/// unverified revision. Here the decision is made BEFORE the source builder is reachable, and the
/// builder is handed <see cref="ApprovedExecutionFacts"/> rather than a connector id — so there is
/// nothing for it to bypass the invariant WITH.
///
/// THE BUILDER IS NOT A PARAMETER, AND THAT IS THE POINT. An earlier shape took
/// <c>IConnectorRuntimeConfigurationBuilder&lt;TConfiguration&gt;</c> as an argument to each Resolve
/// call. That left the gate correct but not ENCAPSULATED: a source execution service had to hold the
/// builder in order to call this service, and anything holding a builder can call
/// <c>builder.Build(...)</c> directly and skip the invariant entirely. The service is now closed over
/// its configuration type and owns the builder through construction, so the only thing a consumer can
/// inject — and therefore the only thing it can call — is the gate itself.
///
/// WHAT IS ENFORCED, GENERICALLY, FOR EVERY SOURCE:
///   1. pending_secret_mutation_id IS NULL                    (the fence)
///   2. verified_configuration_revision IS NOT NULL           (the one-way latch)   [operational]
///   3. verified_configuration_revision == configuration_revision                   [operational]
///   4. configuration_schema_version == provider SchemaVersion
///   plus: a registered configuration provider, a structurally resolvable credential_ref, and
///   exact ordinal agreement between the builder's source system and the persisted one.
///
/// ONE ROW VERSION. Exactly one <c>GetOwnershipRowAsync</c> read backs a resolution, and every fact
/// handed onward is projected from that instance. Ownership derived across two reads can describe a
/// state the database was never in — see that method's own doc comment — and this type is the reason
/// no source-specific code needs a second read.
///
/// TWO INTENTS, NEVER A BOOLEAN. <c>Resolve(..., bool allowUnverified)</c> would put the eligibility
/// decision in the caller's hands, which is the one place it must never live. A caller selects a
/// legitimate OPERATION; it cannot assert that the invariant does not apply to it.
///
/// LIVE. Every ordinary operation reaches its source through this gate: test-connection through the
/// generic test-connection orchestrator (desired-for-verification intent), and discovery, sync and
/// backfill through the generic operational orchestrator (operational intent), for Odoo and — for test
/// connection and discovery — Business Central.
/// </summary>
public interface IConnectorExecutionEligibilityService<TConfiguration>
    where TConfiguration : class
{
    /// <summary>
    /// What may be ACTED ON: discovery, sync, backfill, scheduler. Requires the full invariant
    /// including the latch and revision equality.
    /// </summary>
    Task<ConnectorExecutionResolution<TConfiguration>> ResolveOperationalAsync(
        ConnectorExecutionContext context,
        CancellationToken ct = default);

    /// <summary>
    /// What an ordinary test-connection should test — the DESIRED configuration, which is not always
    /// what may be acted on.
    ///
    /// Relaxes ONLY the latch and revision-equality clauses, because testing is precisely the way out
    /// of an unverified state. The pending-mutation fence, schema matching and credential validity
    /// all still apply: mid-mutation the credential is legitimately ambiguous, so there is nothing
    /// meaningful to test.
    ///
    /// THIS DOES NOT VERIFY ANYTHING. No caller of this method writes
    /// <c>verified_configuration_revision</c>; see the workstream blocker.
    /// </summary>
    Task<ConnectorExecutionResolution<TConfiguration>> ResolveDesiredForVerificationAsync(
        ConnectorExecutionContext context,
        CancellationToken ct = default);
}

/// <summary>
/// Scoped and stateless: the tenant arrives per call and is never cached on the instance.
///
/// CLOSED OVER ONE CONFIGURATION TYPE, WITH NO REGISTRY. Each source registers its own closed
/// generic pair — <c>IConnectorRuntimeConfigurationBuilder&lt;TConfiguration&gt;</c> and
/// <c>IConnectorExecutionEligibilityService&lt;TConfiguration&gt;</c> — so the type parameter is the
/// ONLY source-specific information that reaches this implementation. No by-source-system runtime
/// registry, no marker interface, no downcast, and no <c>object</c>/<c>dynamic</c>/<c>JsonElement</c>
/// anywhere on the path.
/// </summary>
public sealed class ConnectorExecutionEligibilityService<TConfiguration>(
    IConnectorConfigurationRepository configuration,
    IConnectorConfigurationProviderResolver providers,
    IConfiguration appConfiguration,
    IConnectorRuntimeConfigurationBuilder<TConfiguration> builder)
    : IConnectorExecutionEligibilityService<TConfiguration>
    where TConfiguration : class
{
    private enum Intent { Operational, DesiredForVerification }

    public Task<ConnectorExecutionResolution<TConfiguration>> ResolveOperationalAsync(
        ConnectorExecutionContext context,
        CancellationToken ct = default)
        => ResolveAsync(context, Intent.Operational, ct);

    public Task<ConnectorExecutionResolution<TConfiguration>> ResolveDesiredForVerificationAsync(
        ConnectorExecutionContext context,
        CancellationToken ct = default)
        => ResolveAsync(context, Intent.DesiredForVerification, ct);

    private async Task<ConnectorExecutionResolution<TConfiguration>> ResolveAsync(
        ConnectorExecutionContext context,
        Intent intent,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The identity is the caller's already-trusted one: the organization from a validated JWT or
        // a trusted internal context, and the connector chosen by route. This service never resolves
        // "the organization's connector for this source system" — that ambiguity is what the whole
        // connector-id programme removed.
        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "Generic execution eligibility requires an explicit connector id; it never infers a " +
                "tenant's sole instance for a source system.",
                nameof(context));
        }

        // ── THE ONE READ ──────────────────────────────────────────────────────
        var row = await configuration.GetOwnershipRowAsync(context.OrganizationId, connectorId, ct);
        if (row is null) return ConnectorExecutionResolution<TConfiguration>.NotFound();

        // The COMPOSED builder must match the row's adapter. Exact ordinal, no trim, no case-fold,
        // no alias — the same identity rule every other connector registry uses. Since the builder
        // now arrives through construction, a mismatch means the wrong closed generic was resolved
        // for this connector: a composition fault, not a connector state. It therefore throws rather
        // than inventing a blocked reason that would have to be given a wire value it must never
        // have.
        if (!string.Equals(builder.SourceSystem, row.SourceSystem, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"A runtime-configuration builder for source system '{builder.SourceSystem}' was " +
                $"used for a connector whose persisted source system is '{row.SourceSystem}'.");
        }

        // ── 1. THE FENCE. Highest precedence, and it applies to BOTH intents ──
        // Mid-mutation the credential is legitimately ambiguous, so nothing may be acted on and
        // nothing meaningful can be tested. Reported from PostgreSQL alone: resolving a credential
        // merely to decide a connector is blocked would contact Vault for a connector nobody may act
        // on.
        if (row.PendingSecretMutationId is not null)
        {
            return ConnectorExecutionResolution<TConfiguration>.Blocked(
                ConnectorExecutionBlockedReason.RecoveryRequired,
                "A credential change is in flight and its outcome is not yet settled.");
        }

        // ── 2. A registered configuration provider, for its schema version ────
        if (!providers.TryResolve(row.SourceSystem, out var provider) || provider is null)
        {
            return ConnectorExecutionResolution<TConfiguration>.Blocked(
                ConnectorExecutionBlockedReason.CredentialInvalid,
                "No configuration provider is registered for this connector's source system.");
        }

        // ── 3. Is there any configuration at all, and which store owns it? ────
        // The fallback branch is entered only when the GENERIC fences allow it: no pending mutation
        // (checked above) and the one-way latch never set. The generic layer knows a fallback exists
        // and that it is permitted — it never reads a key from it, and never names a migration state.
        var fallbackPermitted = row.IsLegacyExecutionPermitted;
        var hasGenericConfiguration = row.ConfigurationRevision > 0;

        if (!hasGenericConfiguration && !fallbackPermitted)
        {
            return ConnectorExecutionResolution<TConfiguration>.Blocked(
                ConnectorExecutionBlockedReason.Unconfigured,
                "This connector has no configuration yet.");
        }

        // A source-managed fallback owns execution while the latch has never been set. Once it is
        // set, generic ownership is permanent and this branch is unreachable — which is exactly the
        // property that stops a post-activation stale revision silently reverting.
        var useFallback = fallbackPermitted && row.VerifiedConfigurationRevision is null;

        if (!useFallback)
        {
            // ── 4. Schema compatibility, both intents ────────────────────────
            // A verification certifies a document against the contract it was tested under, so a
            // provider version bump must block rather than silently reinterpret a stored document.
            if (row.ConfigurationSchemaVersion != provider.Definition.SchemaVersion)
            {
                return ConnectorExecutionResolution<TConfiguration>.Blocked(
                    ConnectorExecutionBlockedReason.SchemaUnsupported,
                    "The stored configuration was written for a different schema version.");
            }

            // ── 5. The latch and revision equality — OPERATIONAL ONLY ────────
            // Relaxed for DesiredForVerification because testing is the way out of that state. The
            // fence above is NOT relaxed, which is what keeps this safe.
            if (intent == Intent.Operational
                && !row.IsOperationallyEligible(provider.Definition.SchemaVersion))
            {
                return ConnectorExecutionResolution<TConfiguration>.Blocked(
                    ConnectorExecutionBlockedReason.NotVerified,
                    row.VerifiedConfigurationRevision is null
                        ? "The configuration has never been verified."
                        : "The configuration changed and has not been verified since.");
            }
        }

        // ── 6. Credential reference: structural validity only, never a read ───
        var credential = TryCredential(row);
        if (credential is null)
        {
            return ConnectorExecutionResolution<TConfiguration>.Blocked(
                ConnectorExecutionBlockedReason.CredentialInvalid,
                "This connector has no usable credential reference.");
        }

        // ── APPROVED. Only now may the source builder run. ────────────────────
        var facts = ApprovedExecutionFacts.From(
            row,
            credential,
            // Passed RAW. Interpreting a runtime hint means knowing that source's key names, which
            // is source-specific knowledge the generic layer must not acquire — it would have to
            // reference an Odoo constant to filter here. The builder filters against
            // ConfigurationRevision, which travels with the facts for exactly that purpose.
            genericRuntimeHint: useFallback ? null : row.GenericRuntimeHint,
            fallback: useFallback && row.LegacySnapshot is not null
                ? new SourceManagedFallbackFacts
                {
                    Snapshot = row.LegacySnapshot,
                    RuntimeHint = row.LegacyRuntimeHint,
                }
                : null);

        var built = builder.Build(facts);
        if (!built.Succeeded || built.Configuration is null)
        {
            // The approved document did not contain what this source needs. Not an eligibility
            // decision — the same meaning the live path reports as a missing required field.
            return ConnectorExecutionResolution<TConfiguration>.Blocked(
                ConnectorExecutionBlockedReason.CredentialInvalid,
                built.Reason ?? "The stored configuration is missing a required connection field.");
        }

        return ConnectorExecutionResolution<TConfiguration>.Eligible(
            built.Configuration,
            // A fallback has no epoch; 0 mirrors what the live path already reports for it.
            useFallback ? 0 : row.ConfigurationRevision,
            useFallback ? null : row.ConfigurationSchemaVersion,
            // A fallback can never be verified: it has no epoch, and verifying it would be an
            // ownership transition, which belongs to one separately gated route.
            canVerify: !useFallback,
            // The PERSISTED identity, from the same row version everything else here came from.
            // Carried so a downstream collaborator can be checked against it without a second read.
            sourceSystem: row.SourceSystem,
            // Runtime Event-Type H1b: the stored declaration from THIS row read, parsed by the one strict
            // parser. No second connector read exists for coverage.
            declaration: StrictEventTypeDeclaration.Parse(row.EventTypeDefinitionsJson),
            // Runtime Event-Type H1c-F3: the fence generation from THIS SAME row read, frozen for the run. A null or
            // non-positive value is corruption V042 rules out and fails closed here (never "assume 1").
            eventTypeFence: ConnectorEventTypeFence.FromPersisted(row.EventTypeFenceGeneration),
            // D-SI-1: the kill-switch from THIS SAME row read. Absent is disabled (fail closed). Not judged here: the gate
            // is shared with non-emitting operations, and only an EMITTING plan is refused for it (the orchestrator).
            enabled: row.Enabled == true);
    }

    private CredentialReference? TryCredential(ConnectorOwnershipRow row)
    {
        try
        {
            return CredentialReferenceResolver.TryResolve(
                row.CredentialRef, appConfiguration, row.OrganizationId, row.ConnectorId);
        }
        catch (CredentialReferenceException)
        {
            // A present-but-unusable reference is a real fault, reported distinctly rather than
            // collapsed into "unconfigured" — those send an operator to different places.
            return null;
        }
    }
}
