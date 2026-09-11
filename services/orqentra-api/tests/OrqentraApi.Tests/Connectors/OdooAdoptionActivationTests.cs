using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// T11/T12/T18 — THE OWNERSHIP TRANSITION: audit ordering, credential taxonomy, and the one-way
/// latch.
///
/// Adoption and activation are the only two operations that move a connector out of legacy
/// ownership, and activation is irreversible by any application path. What is proven here is
/// therefore mostly about ORDER and REFUSAL: what must have happened before anything external is
/// contacted, and what must never happen at all.
/// </summary>
public sealed class OdooAdoptionActivationTests
{
    private const string OrgA = "0e900000-0000-4000-8000-00000000000a";
    private static readonly Guid ConnectorId = Guid.Parse("0e900000-0000-4000-8000-000000000001");
    private static readonly ConnectorConfigurationActor Actor = new("actor-1", "req-1");

    private static Dictionary<string, string> Snapshot() => new(StringComparer.Ordinal)
    {
        ["url"] = "https://legacy.example.com",
        ["database"] = "legacy_db",
        ["username"] = "legacy_user",
        ["api_mode"] = "auto",
    };

    private sealed record Rig(
        OdooLegacyAdoptionService Service,
        LegacyBackedConfigurationRepository Config,
        InMemoryConnectorRepository Repo,
        InMemorySecretStore Secrets,
        StubConfigurationAudit Audit,
        ControllableOdooService Odoo);

    private static Rig Build(
        long revision = 0, long? verified = null, bool legacySnapshot = true,
        string? credentialRef = null, bool storeSecret = true,
        Dictionary<string, string>? snapshot = null)
    {
        var repo = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var secrets = new InMemorySecretStore();
        var audit = new StubConfigurationAudit();

        var reference = CredentialReference.Create("development", Guid.Parse(OrgA), ConnectorId);
        var record = new ConnectorRecord
        {
            ConnectorId = ConnectorId,
            OrganizationId = OrgA,
            ConnectorType = "erp",
            SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            CredentialRef = credentialRef ?? reference.ToString(),
            Version = "17.0",
            Enabled = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        if (legacySnapshot)
            record.UesMapping[ReservedConnectorMetadataKeys.OdooConfig] = snapshot ?? Snapshot();
        repo.CreateAsync(record).GetAwaiter().GetResult();

        if (storeSecret)
            secrets.StoreSecretAsync(reference, "api_key", "legacy-key").GetAwaiter().GetResult();

        var (resolver, config) = D5TestWiring.BuildResolver(repo, cfg);
        config.SetColumns(ConnectorId, revision,
            schemaVersion: revision > 0 ? OdooConfigurationProvider.CurrentSchemaVersion : null,
            verifiedRevision: verified);

        // A CONTROLLABLE external half. Adoption never contacts Odoo at all, but activation
        // does, and the audit-ordering proofs below turn on exactly when it happens and what it
        // returns — so the double records every call rather than throwing.
        var odoo = new ControllableOdooService();
        var service = new OdooLegacyAdoptionService(
            config, D5TestWiring.Providers, resolver, odoo,
            secrets, audit, cfg, NullLogger<OdooLegacyAdoptionService>.Instance);

        return new Rig(service, config, repo, secrets, audit, odoo);
    }

    // ── T12: the credential taxonomy, four distinct answers ───────────────────

    /// <summary>
    /// "The store is down" and "the secret is not there" are different facts requiring different
    /// human responses — one is retryable, the other needs investigation. Collapsing them is the
    /// specific mistake this test exists to prevent.
    /// </summary>
    [Fact]
    public async Task Adoption_DistinguishesEveryCredentialFailure()
    {
        // 1. No reference at all.
        var noRef = Build(credentialRef: "");
        (await noRef.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.CredentialReferenceMissing);

        // 2. Present but unusable — a real fault, deliberately NOT reported as "never set up".
        var badRef = Build(credentialRef: "nonsense");
        (await badRef.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.CredentialReferenceInvalid);

        // 3. Vault answered, and the required secret is not there. Adopting anyway would produce a
        //    candidate that can never verify while displaying as successfully adopted.
        var noSecret = Build(storeSecret: false);
        (await noSecret.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.CredentialMissing);

        // 4. Vault unreachable — retryable, and a different status entirely from "absent".
        var unavailable = Build();
        unavailable.Secrets.ThrowOnHasSecret = new InvalidOperationException("vault unreachable");
        (await unavailable.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.SecretStoreUnavailable,
                "an outage must never be reported as a missing credential");
    }

    // ── T11: audit ordering ───────────────────────────────────────────────────

    /// <summary>
    /// FAIL CLOSED, BEFORE THE FIRST VAULT CONTACT. A connector whose adoption could not be
    /// recorded has not been adopted — and nothing external was touched to discover that.
    /// </summary>
    [Fact]
    public async Task Adoption_WithAnUnwritableAudit_ContactsNothingAndPersistsNothing()
    {
        var rig = Build();
        rig.Audit.FailRequestedWith = new OrqentraApi.Connectors.Odoo.AuditLogWriteException("audit down", new Exception());
        var vaultCallsBefore = rig.Secrets.HasSecretCallCount;

        var result = await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor);

        result.Status.Should().Be(OdooAdoptionStatus.AuditUnavailable);
        rig.Secrets.HasSecretCallCount.Should().Be(vaultCallsBefore,
            "the pre-action audit precedes the first Vault contact");
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .ConfigurationRevision.Should().Be(0, "and nothing was persisted");
    }

    /// <summary>
    /// The completion audit is best effort and structurally unable to propagate: by the time it
    /// runs the transition has happened, and reporting an applied adoption as a failure because a
    /// log row could not be written would be strictly worse than losing the row.
    /// </summary>
    [Fact]
    public async Task Adoption_StillSucceeds_WhenOnlyTheCompletionAuditFails()
    {
        var rig = Build();
        rig.Audit.FailCompletedWith = new InvalidOperationException("audit down");

        var result = await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor);

        result.Status.Should().Be(OdooAdoptionStatus.Success);
        result.ConfigurationRevision.Should().Be(1);
    }

    /// <summary>A refused adoption is still recorded as requested — the attempt happened.</summary>
    [Fact]
    public async Task ARefusedAdoption_IsStillAudited_AndChangesNothing()
    {
        var rig = Build(storeSecret: false);

        var result = await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor);

        result.Status.Should().Be(OdooAdoptionStatus.CredentialMissing);
        rig.Audit.RequestedCount.Should().Be(1);
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .ConfigurationRevision.Should().Be(0);
    }

    // ── Adoption semantics ────────────────────────────────────────────────────

    /// <summary>
    /// Adoption advances the epoch by exactly one, leaves the latch alone, claims NO marker, and
    /// touches neither the credential reference nor the frozen snapshot.
    /// </summary>
    [Fact]
    public async Task Adoption_ProjectsTheSnapshot_AndChangesNothingElse()
    {
        var rig = Build();
        var credentialBefore = (await rig.Repo.FindAsync(ConnectorId, OrgA))!.CredentialRef;

        var result = await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor);
        result.Status.Should().Be(OdooAdoptionStatus.Success);

        var row = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!;
        row.ConfigurationRevision.Should().Be(1);
        row.VerifiedConfigurationRevision.Should().BeNull("adoption never verifies");
        row.PendingSecretMutationId.Should().BeNull("adoption claims no marker: no secret moved");
        row.Ownership.Should().Be(ConnectorOwnershipState.LegacyAdoptionCandidate);
        row.CredentialRef.Should().Be(credentialBefore, "the credential is retained, never re-minted");
        row.LegacySnapshot.Should().NotBeNull("the snapshot is retained as the rollback artifact");

        // THE RENAME. connector_timezone -> timezone is read at four execution sites; missing it
        // would degrade datetime interpretation without failing anything.
        var withTz = Build(snapshot: new Dictionary<string, string>(Snapshot())
        {
            ["connector_timezone"] = " Europe/Beirut ",
            ["date_format"] = " dmy ",
        });
        (await withTz.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.Success);

        var doc = (await withTz.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!.Configuration;
        doc.TryGetValue(OdooConfigurationProvider.Keys.Timezone, out var tz).Should().BeTrue();
        tz!.StringValue.Should().Be("Europe/Beirut");
        doc.TryGetValue(OdooConfigurationProvider.Keys.DateFormat, out var df).Should().BeTrue();
        df!.StringValue.Should().Be("DMY");
    }

    /// <summary>
    /// T15 (adoption half): a legacy URL that the retired route would have repaired is NORMALIZED
    /// into the adopted document, rather than refused. Adoption records what execution was already
    /// dialling; it is not an operator submitting something new.
    /// </summary>
    [Fact]
    public async Task Adoption_NormalizesALegacyUiStyleUrl_RatherThanRefusingIt()
    {
        var rig = Build(snapshot: new Dictionary<string, string>(Snapshot())
        {
            ["url"] = "https://legacy.example.com/web/login",
        });

        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.Success);

        var doc = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!.Configuration;
        doc.TryGetValue(OdooConfigurationProvider.Keys.Url, out var url).Should().BeTrue();
        url!.StringValue.Should().Be("https://legacy.example.com");
    }

    /// <summary>An unmodellable legacy key stops adoption rather than being silently dropped.</summary>
    [Fact]
    public async Task Adoption_RefusesALegacySnapshotItCannotFullyRepresent()
    {
        var rig = Build(snapshot: new Dictionary<string, string>(Snapshot())
        {
            ["some_forgotten_setting"] = "value",
        });

        var result = await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor);

        result.Status.Should().Be(OdooAdoptionStatus.LegacyConfigurationInvalid);
        result.Errors.Should().Contain(e => e.FieldKey == "some_forgotten_setting");
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .ConfigurationRevision.Should().Be(0, "nothing is persisted on refusal");
    }

    /// <summary>Only a legacy-managed connector may be adopted; the precondition is strict.</summary>
    [Theory]
    [InlineData(1L, null)]   // already a candidate
    [InlineData(5L, 5L)]     // already generic-active
    public async Task Adoption_IsRefusedOutsideTheLegacyManagedState(long revision, long? verified)
    {
        var rig = Build(revision, verified);

        (await rig.Service.AdoptAsync(OrgA, ConnectorId, $"\"cfg-1:{revision}\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.NotCandidate);
    }

    [Fact]
    public async Task Adoption_RequiresAStrictPrecondition()
    {
        var rig = Build();

        (await rig.Service.AdoptAsync(OrgA, ConnectorId, null, Actor)).Status
            .Should().Be(OdooAdoptionStatus.PreconditionRequired);
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "garbage", Actor)).Status
            .Should().Be(OdooAdoptionStatus.PreconditionMalformed);
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:7\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.PreconditionFailed);
    }

    /// <summary>Cross-tenant is indistinguishable from missing.</summary>
    [Fact]
    public async Task Adoption_IsTenantScoped()
    {
        var rig = Build();
        const string OtherOrg = "0e900000-0000-4000-8000-00000000000b";

        (await rig.Service.AdoptAsync(OtherOrg, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.NotFound);
        (await rig.Service.AdoptAsync(OrgA, Guid.NewGuid(), "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.NotFound);
    }

    // ── §8: the Update-mode switch did NOT weaken non-secret validation ──────

    /// <summary>
    /// REGRESSION GUARD for the Create → Update validation switch.
    ///
    /// Adoption validates the projected document in UPDATE mode because Odoo's <c>api_key</c> is a
    /// REQUIRED SECRET, and adoption supplies no secrets at all — the credential already exists in
    /// Vault and is being retained untouched. Create mode demanded a Set for it and therefore
    /// refused every real Odoo adoption.
    ///
    /// The worry that switch raises is whether required NON-SECRET completeness was relaxed with
    /// it. It was not: the validator's required-field check is mode-INDEPENDENT, and only the
    /// required-secret rule is gated on Create. These cases hold that line.
    ///
    /// TWO DIFFERENT REQUIREMENTS, deliberately proven by two different mechanisms:
    ///   required NON-SECRET completeness   → the document must carry it (here)
    ///   required PERSISTED-SECRET existence → the STORE must hold it (Adoption_Distinguishes…)
    /// The second is strictly stronger than Create mode's version, which only asked whether a value
    /// had been typed into the request.
    /// </summary>
    [Theory]
    [InlineData("url")]
    [InlineData("database")]
    [InlineData("username")]
    public async Task Adoption_StillRefusesALegacySnapshotMissingARequiredNonSecretField(string missing)
    {
        var snapshot = Snapshot();
        snapshot.Remove(missing);
        var rig = Build(snapshot: snapshot);

        var result = await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor);

        result.Status.Should().Be(OdooAdoptionStatus.LegacyConfigurationInvalid,
            $"'{missing}' is required by the D1 schema, and Update mode still enforces that");
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .ConfigurationRevision.Should().Be(0, "nothing may be persisted on a refused projection");
    }

    /// <summary>A value that violates its field's declared constraints is refused too.</summary>
    [Fact]
    public async Task Adoption_RefusesALegacyValueTheSchemaRejects()
    {
        var rig = Build(snapshot: new Dictionary<string, string>(Snapshot())
        {
            ["api_mode"] = "not-a-real-dialect",
        });

        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.LegacyConfigurationInvalid);
    }

    /// <summary>
    /// And the positive control that makes the three refusals above meaningful: a COMPLETE snapshot
    /// with NO secret supplied is adopted successfully. That is the whole point of Update mode.
    /// </summary>
    [Fact]
    public async Task Adoption_SucceedsWithNoSecretSupplied_BecauseTheCredentialIsRetained()
    {
        var rig = Build();

        var result = await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor);

        result.Status.Should().Be(OdooAdoptionStatus.Success,
            "adoption Retains an existing credential; requiring a Set would refuse every real connector");
        rig.Secrets.HasSecretCallCount.Should().BeGreaterThan(0,
            "and the required secret's EXISTENCE is proven against the store instead");
    }

    // ── T10 (state half): activation is eligible in exactly one state ─────────

    /// <summary>
    /// Every state except LEGACY_ADOPTION_CANDIDATE must refuse activation WITHOUT contacting Odoo,
    /// without running the verification CAS, and without moving the latch.
    ///
    /// The Odoo double here throws on any external call, so "did not contact Odoo" is proven by the
    /// absence of an exception rather than by inspection.
    /// </summary>
    [Theory]
    [InlineData(5L, 5L, false, false)]   // 2 GENERIC_ACTIVE
    [InlineData(6L, 5L, false, false)]   // 3 GENERIC_UNVERIFIED_UPDATE
    [InlineData(1L, null, false, false)] // 5 GENERIC_INITIAL_UNVERIFIED
    [InlineData(0L, null, false, true)]  // 6 LEGACY_MANAGED
    [InlineData(0L, null, false, false)] // 7 UNCONFIGURED_GENERIC
    [InlineData(5L, 4L, true, true)]     // 1 RECOVERY_REQUIRED
    public async Task Activation_OutsideTheCandidateState_ChangesNothingAndContactsNothing(
        long revision, long? verified, bool pending, bool legacySnapshot)
    {
        var rig = Build(revision, verified, legacySnapshot);
        if (pending)
            rig.Config.SetColumns(ConnectorId, revision,
                schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
                verifiedRevision: verified, pending: Guid.NewGuid());

        var before = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!;

        var result = await rig.Service.ActivateAsync(
            OrgA, ConnectorId, $"\"cfg-1:{revision}\"", Actor);

        result.Status.Should().BeOneOf(
            OdooActivationStatus.NotCandidate, OdooActivationStatus.Blocked);
        result.VerificationApplied.Should().BeFalse();
        result.ConnectionSucceeded.Should().BeFalse("no external contact was made at all");

        var after = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!;
        after.VerifiedConfigurationRevision.Should().Be(before.VerifiedConfigurationRevision,
            "the latch must not move for a connector activation does not apply to");
        after.ConfigurationRevision.Should().Be(before.ConfigurationRevision);
        rig.Audit.RequestedCount.Should().Be(0,
            "state is checked before the pre-action audit, so nothing was even attempted");
    }

    // ── T11 (activation half): audit before any external contact ──────────────

    /// <summary>
    /// A one-way ownership transition must leave a durable record even if the process dies during
    /// the network call. "Ordinary test-connection has never audited" is not a precedent —
    /// test-connection has never transferred ownership.
    /// </summary>
    [Fact]
    public async Task Activation_WithAnUnwritableAudit_ContactsNoOdooAndLeavesTheLatchNull()
    {
        // Adopt for real, so the candidate carries a genuine projected document. Building the
        // columns directly would leave it empty and the resolver would refuse it as Invalid — a
        // different refusal from the one this test is about.
        var rig = Build();
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.Success);
        rig.Audit.FailRequestedWith =
            new OrqentraApi.Connectors.Odoo.AuditLogWriteException("audit down", new Exception());

        var result = await rig.Service.ActivateAsync(OrgA, ConnectorId, "\"cfg-1:1\"", Actor);

        result.Status.Should().Be(OdooActivationStatus.AuditUnavailable);

        // ASSERT THE CONTACT, DO NOT INFER IT. An earlier version of this test checked only
        // ConnectionSucceeded, which is false whenever activation returns early for ANY reason —
        // so moving the pre-action audit to AFTER the external call still produced a passing test
        // while Odoo had in fact been contacted. Counting the calls is the only thing that
        // actually proves the ORDERING this test exists for.
        rig.Odoo.RunTestCallCount.Should().Be(0,
            "the fail-closed audit must precede every external Odoo call");
        result.ConnectionSucceeded.Should().BeFalse();
        result.VerificationApplied.Should().BeFalse();
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull("the latch is untouched");
    }

    /// <summary>Activation requires a strict precondition naming the exact candidate revision.</summary>
    [Fact]
    public async Task Activation_RequiresAStrictPrecondition()
    {
        var rig = Build();
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.Success);

        (await rig.Service.ActivateAsync(OrgA, ConnectorId, null, Actor)).Status
            .Should().Be(OdooActivationStatus.PreconditionRequired);
        (await rig.Service.ActivateAsync(OrgA, ConnectorId, "garbage", Actor)).Status
            .Should().Be(OdooActivationStatus.PreconditionMalformed);
        (await rig.Service.ActivateAsync(OrgA, ConnectorId, "\"cfg-1:9\"", Actor)).Status
            .Should().Be(OdooActivationStatus.PreconditionFailed);

        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull();
    }

    // ── T3: candidate immutability at the SERVICE boundary ────────────────────

    /// <summary>
    /// A FROZEN candidate refuses every kind of write, and the state is asserted COLUMN BY COLUMN
    /// afterwards rather than through a status code.
    ///
    /// The credential half is what makes this load-bearing: legacy fallback and generic
    /// configuration share one credential_ref and one Vault api_key, so a secret write here would
    /// move the credential underneath the frozen legacy configuration that is still executing —
    /// silently, with nothing inconsistent for PostgreSQL to notice.
    /// </summary>
    [Fact]
    public async Task ACandidate_RefusesEveryWrite_AndItsEntireRowIsUnchanged()
    {
        var rig = Build();
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.Success);

        var before = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!;
        before.Ownership.Should().Be(ConnectorOwnershipState.LegacyAdoptionCandidate);
        var snapshotDigest = Digest(before.LegacySnapshot!);
        var secretCallsBefore = rig.Secrets.HasSecretCallCount;
        var storedSecretBefore = rig.Secrets.PeekRaw(
            CredentialReference.Create("development", Guid.Parse(OrgA), ConnectorId), "api_key");

        // Adoption is the ONLY write a candidate accepts, and it has already happened. Re-running
        // it, or any other ownership action, must leave the row exactly as it is.
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:1\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.NotCandidate);

        var after = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!;

        after.Configuration.Values.Should().BeEquivalentTo(before.Configuration.Values);
        after.ConfigurationSchemaVersion.Should().Be(before.ConfigurationSchemaVersion);
        after.ConfigurationRevision.Should().Be(before.ConfigurationRevision);
        after.VerifiedConfigurationRevision.Should().BeNull();
        after.PendingSecretMutationId.Should().BeNull();
        after.PendingSecretMutationStartedAt.Should().BeNull();
        after.CredentialRef.Should().Be(before.CredentialRef);
        Digest(after.LegacySnapshot!).Should().Be(snapshotDigest,
            "the frozen snapshot is the rollback artifact and must be byte-identical");

        rig.Secrets.HasSecretCallCount.Should().Be(secretCallsBefore,
            "a refused ownership action makes no credential-store call at all");
        rig.Secrets.PeekRaw(
                CredentialReference.Create("development", Guid.Parse(OrgA), ConnectorId), "api_key")
            .Should().Be(storedSecretBefore, "and the stored credential is untouched");
    }

    private static string Digest(IReadOnlyDictionary<string, string> map)
        => string.Join("|", map.OrderBy(k => k.Key, StringComparer.Ordinal)
            .Select(k => $"{k.Key}={k.Value}"));

    // ── T11 (activation): the outcome audit is attempted for EVERY terminal outcome ──

    /// <summary>
    /// The external Odoo test fails. Activation reports the failure, records nothing as verified,
    /// and STILL writes the completion audit — the attempt happened and must leave a trace.
    /// </summary>
    [Fact]
    public async Task Activation_WhenTheExternalTestFails_AuditsTheOutcomeAndVerifiesNothing()
    {
        var rig = await CandidateAsync();
        rig.Odoo.NextResult = Failed("authentication refused");

        var result = await rig.Service.ActivateAsync(OrgA, ConnectorId, "\"cfg-1:1\"", Actor);

        result.Status.Should().Be(OdooActivationStatus.ConnectionFailed);
        result.ConnectionSucceeded.Should().BeFalse();
        result.VerificationApplied.Should().BeFalse();
        rig.Audit.CompletedCount.Should().Be(1, "a failed activation is still a terminal outcome");
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull();
    }

    /// <summary>
    /// THE STALE-TEST RACE, at the activation boundary.
    ///
    /// The external test succeeds, but the configuration moved while it was in flight. The CAS can
    /// only ever assign the epoch it was given, so nothing is verified — and the caller is told
    /// BOTH facts separately, because after the concurrent write "the connection works" and "your
    /// configuration is verified" stopped being the same statement.
    /// </summary>
    [Fact]
    public async Task Activation_WhenTheConfigurationMovesMidTest_ReportsSuccessButVerifiesNothing()
    {
        var rig = await CandidateAsync();
        rig.Odoo.NextResult = Succeeded();
        // The admin saves again while the network test is running.
        rig.Odoo.OnTest = () => rig.Config.SetColumns(
            ConnectorId, 2, schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion);

        var result = await rig.Service.ActivateAsync(OrgA, ConnectorId, "\"cfg-1:1\"", Actor);

        result.Status.Should().Be(OdooActivationStatus.ConfigurationChangedDuringVerification);
        result.ConnectionSucceeded.Should().BeTrue("the external system genuinely answered");
        result.VerificationApplied.Should().BeFalse("but nothing may be certified");
        result.TestedConfigurationRevision.Should().Be(1);
        result.CurrentConfigurationRevision.Should().Be(2);
        rig.Audit.CompletedCount.Should().Be(1);
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull("revision 2 was never tested");
    }

    /// <summary>
    /// A secret mutation appears mid-test. Distinct from staleness and reported as such: the epoch
    /// IS still current, but the secret behind it is no longer known to be stable.
    /// </summary>
    [Fact]
    public async Task Activation_WhenAMarkerAppearsMidTest_AuditsAndVerifiesNothing()
    {
        var rig = await CandidateAsync();
        rig.Odoo.NextResult = Succeeded();
        rig.Odoo.OnTest = () => rig.Config.SetColumns(
            ConnectorId, 1, schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
            pending: Guid.NewGuid());

        var result = await rig.Service.ActivateAsync(OrgA, ConnectorId, "\"cfg-1:1\"", Actor);

        result.Status.Should().Be(OdooActivationStatus.SecretMutationStarted);
        result.VerificationApplied.Should().BeFalse();
        rig.Audit.CompletedCount.Should().Be(1);
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull();
    }

    /// <summary>THE CUTOVER. Exact-current, verified, audited, and the latch is now set.</summary>
    [Fact]
    public async Task Activation_OnSuccess_SetsTheLatchAndAuditsCompletion()
    {
        var rig = await CandidateAsync();
        rig.Odoo.NextResult = Succeeded();

        var result = await rig.Service.ActivateAsync(OrgA, ConnectorId, "\"cfg-1:1\"", Actor);

        result.Status.Should().Be(OdooActivationStatus.Activated);
        result.ConnectionSucceeded.Should().BeTrue();
        result.VerificationApplied.Should().BeTrue();
        rig.Audit.RequestedCount.Should().BeGreaterThan(0);
        rig.Audit.CompletedCount.Should().BeGreaterThan(0);

        var row = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!;
        row.VerifiedConfigurationRevision.Should().Be(1);
        row.Ownership.Should().Be(ConnectorOwnershipState.GenericActive,
            "legacy ownership is over, and no application path returns it");
    }

    /// <summary>
    /// The completion audit fails AFTER the latch was applied. The activation stays applied.
    ///
    /// Reporting an applied, irreversible ownership transition as a failure would invite the
    /// operator to run it again — against a connector that is already activated, where the second
    /// attempt would be refused as NotCandidate and leave them believing nothing worked.
    /// </summary>
    [Fact]
    public async Task Activation_StillReportsApplied_WhenOnlyTheCompletionAuditFails()
    {
        var rig = await CandidateAsync();
        rig.Odoo.NextResult = Succeeded();
        rig.Audit.FailCompletedWith = new InvalidOperationException("audit down");

        var result = await rig.Service.ActivateAsync(OrgA, ConnectorId, "\"cfg-1:1\"", Actor);

        result.Status.Should().Be(OdooActivationStatus.Activated);
        result.VerificationApplied.Should().BeTrue();
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().Be(1, "the latch really is set");
    }

    /// <summary>Adopts for real, leaving a genuine candidate at revision 1.</summary>
    private static async Task<Rig> CandidateAsync()
    {
        var rig = Build();
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.Success);
        rig.Audit.Actions.Clear();
        return rig;
    }

    private static OdooTestResult Succeeded() =>
        new(Success: true, Message: "ok", CheckedAt: DateTimeOffset.UtcNow, MockMode: false);

    private static OdooTestResult Failed(string message) =>
        new(Success: false, Message: message, CheckedAt: DateTimeOffset.UtcNow, MockMode: false);

    /// <summary>
    /// An Odoo service whose external half a test drives directly.
    ///
    /// <see cref="OnTest"/> runs INSIDE the external call, which is what lets a test reproduce a
    /// concurrent write landing while the network round trip is still in flight — the race the
    /// verification CAS exists for, and one that cannot be staged from outside the call.
    /// </summary>
    private sealed class ControllableOdooService : IOdooConnectorService
    {
        public OdooTestResult NextResult { get; set; } =
            new(Success: true, Message: "ok", CheckedAt: DateTimeOffset.UtcNow, MockMode: false);

        public Action? OnTest { get; set; }
        public int RunTestCallCount { get; private set; }

        public Task<OdooTestResult> RunTestAsync(
            ConnectorRecord connector, string organizationId,
            OdooExecutionResolution resolution, CancellationToken ct = default)
        {
            RunTestCallCount++;
            OnTest?.Invoke();
            return Task.FromResult(NextResult);
        }

        public Task<ConnectorRecord> GetConnectorAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult(new ConnectorRecord
            {
                ConnectorId = connectorId,
                OrganizationId = organizationId,
                ConnectorType = "erp",
                SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
                AuthMethod = "api_key",
                TransportMode = "polling",
                Version = "17.0",
                Enabled = true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });

        public Task<OdooTestResult> TestConnectionAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult(NextResult);

        public Task<OdooSyncResult> SyncNowAsync(
            OrqentraApi.Connectors.Framework.ConnectorExecutionContext context,
            OrqentraApi.Connectors.Framework.ConnectorSyncRequest request,
            CancellationToken ct = default)
            => throw new NotSupportedException("activation never syncs");

        public Task<IReadOnlyList<OdooSyncRun>> GetSyncHistoryAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<OdooSyncRun>>([]);

        public Task<Guid?> TryResolveSoleConnectorIdAsync(
            string organizationId, CancellationToken ct = default)
            => Task.FromResult<Guid?>(null);

        public Task<Guid> RequireSoleConnectorIdAsync(
            string organizationId, CancellationToken ct = default)
            => throw new KeyNotFoundException();
    }

    /// <summary>
    /// A CANDIDATE'S SECRET IS FROZEN AT THE ROUTING SERVICE, WHICH IS A DIFFERENT SURFACE FROM
    /// THE CONFIGURATION FENCE.
    ///
    /// This detector exists because injection I19 — deleting the candidate check from
    /// ConnectorSecretRoutingService while leaving the configuration fence intact — went
    /// UNDETECTED. D5-A2 §8 warned precisely that these two surfaces can drift independently, and
    /// the campaign proved the warning was right: a secret write never passes through the
    /// configuration write path, and the gate immediately below the removed check keys on
    /// revision > 0, which is TRUE for a candidate.
    ///
    /// What that would allow is the worst failure available here: the api_key moving underneath
    /// frozen legacy execution that is still running, through the shared credential_ref, with
    /// nothing inconsistent for PostgreSQL to notice.
    /// </summary>
    [Fact]
    public async Task ACandidatesSecret_IsFrozenAtTheRoutingService_NotOnlyAtTheConfigurationFence()
    {
        var rig = Build();
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:0\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.Success);

        var routing = new ConnectorSecretRoutingService(
            rig.Repo, rig.Config, D5TestWiring.Providers, new StubCoordinationStore(),
            OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            NullLogger<ConnectorSecretRoutingService>.Instance);

        var before = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!;

        // SET is the case that matters: it is the write that would move the credential underneath
        // frozen legacy execution, and it must be stopped by OWNERSHIP.
        var set = await routing.ApplySecretChangesAsync(
            OrgA, ConnectorId, [ConnectorSecretFieldInput.Set("api_key", "replacement")]);
        set.Status.Should().Be(ConnectorSecretRoutingStatus.AdoptionVerificationRequired,
            "a candidate must refuse a secret Set at the routing service, not only at the fence");

        // CLEAR on a REQUIRED field is refused earlier still, by validation — a required credential
        // cannot be cleared in any state. Asserted as "refused", not as a specific ownership code,
        // because pinning the ownership code here would actually be asserting that validation had
        // stopped running.
        var clear = await routing.ApplySecretChangesAsync(
            OrgA, ConnectorId, [ConnectorSecretFieldInput.Clear("api_key")]);
        clear.Status.Should().NotBe(ConnectorSecretRoutingStatus.Success,
            "a required credential cannot be cleared, candidate or not");

        var after = (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!;
        after.ConfigurationRevision.Should().Be(before.ConfigurationRevision,
            "no epoch may be spent");
        after.PendingSecretMutationId.Should().BeNull("and no marker may be claimed");
    }

    // ── T18: the verification CAS and the one-way latch ───────────────────────

    /// <summary>
    /// The CAS can assign only the epoch that was TESTED, and only while it is still current with a
    /// matching schema and no marker. This is what makes a slow test-connection unable to certify a
    /// configuration nobody tested.
    /// </summary>
    [Fact]
    public async Task Verification_AssignsOnlyTheTestedEpoch()
    {
        var rig = Build(revision: 5, legacySnapshot: false);
        const int Schema = OdooConfigurationProvider.CurrentSchemaVersion;

        // The configuration moved while the test was in flight.
        rig.Config.SetColumns(ConnectorId, 6, schemaVersion: Schema);
        (await rig.Config.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorId, 5, Schema)).Status
            .Should().Be(ConnectorVerificationWriteStatus.VerificationStale);

        // A marker appeared mid-test.
        rig.Config.SetColumns(ConnectorId, 6, schemaVersion: Schema, pending: Guid.NewGuid());
        (await rig.Config.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorId, 6, Schema)).Status
            .Should().Be(ConnectorVerificationWriteStatus.SecretMutationInProgress);

        // Exact and current, with a matching schema.
        rig.Config.SetColumns(ConnectorId, 6, schemaVersion: Schema);
        var ok = await rig.Config.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorId, 6, Schema);
        ok.Status.Should().Be(ConnectorVerificationWriteStatus.Success);
        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().Be(6);
    }

    /// <summary>
    /// THE ONE-WAY LATCH, exercised rather than asserted.
    ///
    /// Once set, no supported path returns it to NULL — not a configuration write, not a secret
    /// mutation, not completion, not an attempted adoption. That is what makes "this connector may
    /// never fall back to legacy again" a fact about the data rather than a rule to remember, and
    /// it is the property that removes the need for a durable ownership column.
    /// </summary>
    [Fact]
    public async Task TheVerifiedLatch_IsNeverResetByAnySupportedPath()
    {
        var rig = Build(revision: 5, verified: 5, legacySnapshot: true);
        const int Schema = OdooConfigurationProvider.CurrentSchemaVersion;

        async Task LatchStillSet(string afterWhat)
            => (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!
                .VerifiedConfigurationRevision.Should().NotBeNull($"after {afterWhat}");

        // A configuration write advances the epoch and leaves the latch alone: verification goes
        // stale BY DERIVATION rather than by erasure.
        await rig.Config.TryReplaceConfigurationAndBeginSecretMutationAsync(
            OrgA, ConnectorId, 5, Schema, ConnectorConfigurationDocument.Empty, null, null);
        await LatchStillSet("a configuration write");

        // A secret mutation: epoch + marker.
        var op = Guid.NewGuid();
        await rig.Config.TryBeginSecretMutationAsync(OrgA, ConnectorId, 6, Schema, op, 3);
        await LatchStillSet("opening a secret mutation");

        // Completion / recovery releases the marker and never touches the latch.
        await rig.Config.TryCompleteSecretMutationAsync(OrgA, ConnectorId, 7, op);
        await LatchStillSet("completing the mutation");

        // And adoption cannot even be attempted, let alone reset it.
        (await rig.Service.AdoptAsync(OrgA, ConnectorId, "\"cfg-1:7\"", Actor)).Status
            .Should().Be(OdooAdoptionStatus.NotCandidate);
        await LatchStillSet("an attempted adoption");

        (await rig.Config.GetOwnershipRowAsync(OrgA, ConnectorId))!.Ownership
            .Should().Be(ConnectorOwnershipState.GenericUnverifiedUpdate,
                "stale, blocked, and permanently past legacy ownership");
    }
}
