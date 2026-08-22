using FluentAssertions;
using Microsoft.Extensions.Logging;
using OrqentraApi.Secrets;
using OrqentraTools.ConnectorSecretMigration;
using OrqentraTools.ConnectorSecretMigration.Legacy;
using Xunit;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// Safety tests for the Phase D Step 3 operator retirement action. Entirely in-memory: no real
/// database, Vault or AES key is required, so every refusal path can be exercised deterministically.
///
/// The subject under test is the ONLY component permitted to delete connector_secrets rows, so
/// these tests are the guard against destroying a credential that was never safely migrated.
/// </summary>
public sealed class LegacySecretRetirementTests
{
    private static readonly Guid Org       = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Connector = Guid.Parse("a1b2c3d4-e5f6-7890-abcd-ef1234567890");
    private const string Env        = "development";
    private const string SecretName = "api_key";
    private const string Plain      = "the-real-odoo-api-key";

    private static string Canonical(Guid org, Guid conn) =>
        $"vault:secret/orqentra/{Env}/organizations/{org}/connectors/{conn}";

    // ── fakes ────────────────────────────────────────────────────────────────

    private sealed class FakeRepo(IReadOnlyList<LegacySecretRow> rows, ConnectorRefInfo? connector) : ILegacySecretRepository
    {
        public bool ThrowOnConnectorLookup { get; init; }
        public Task<IReadOnlyList<LegacySecretRow>> ListLegacySecretsAsync(CancellationToken ct) => Task.FromResult(rows);
        public Task<ConnectorRefInfo?> GetConnectorRefAsync(Guid o, Guid c, CancellationToken ct)
        {
            if (ThrowOnConnectorLookup) throw new InvalidOperationException("db down");
            return Task.FromResult(connector);
        }
        public Task<IReadOnlyList<PreflightRawRow>> ListPreflightRowsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<PreflightRawRow>>([]);
    }

    /// <summary>Passthrough "decryptor": ciphertext is "enc:" + plaintext.</summary>
    private sealed class FakeDecryptor(bool throws = false) : ISecretEncryptor
    {
        public string Encrypt(string p) => "enc:" + p;
        public string Decrypt(string c)
        {
            if (throws) throw new InvalidOperationException("bad key");
            return c.StartsWith("enc:", StringComparison.Ordinal) ? c["enc:".Length..] : c;
        }
    }

    private sealed class FakeVault(string? value, bool throws = false) : ISecretStore
    {
        public Task<string?> GetSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
        {
            if (throws) throw new InvalidOperationException("vault unavailable");
            return Task.FromResult(n == SecretName ? value : null);
        }
        public Task StoreSecretAsync(CredentialReference r, string n, string v, CancellationToken ct = default)
            => throw new InvalidOperationException("retirement must never write to Vault");
        public Task ApplySecretChangesAsync(CredentialReference r, IReadOnlyList<SecretFieldChange> c, CancellationToken ct = default)
            => throw new InvalidOperationException("retirement must never delete from Vault");
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference r, CancellationToken ct = default)
            => throw new InvalidOperationException("retirement must never delete from Vault");
        public Task<bool> HasSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
            => Task.FromResult(value is not null);
    }

    private sealed class SpyDeleter(int affected = 1, bool throws = false) : ILegacySecretDeleter
    {
        public List<(Guid Org, Guid Conn, string Name)> Calls { get; } = [];
        public Task<int> DeleteExactAsync(Guid o, Guid c, string n, CancellationToken ct)
        {
            Calls.Add((o, c, n));
            if (throws) throw new InvalidOperationException("db failure mid-delete");
            return Task.FromResult(affected);
        }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState s) where TState : notnull => null;
        public bool IsEnabled(LogLevel l) => true;
        public void Log<TState>(LogLevel l, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
            => Lines.Add(fmt(state, ex));
    }

    private static (LegacySecretRetirer Retirer, SpyDeleter Deleter, CapturingLogger Log) Build(
        IReadOnlyList<LegacySecretRow>? rows = null,
        ConnectorRefInfo? connector = null,
        string? vaultValue = Plain,
        bool vaultThrows = false,
        bool decryptThrows = false,
        int affected = 1,
        bool deleteThrows = false,
        bool repoThrows = false)
    {
        rows ??= [new LegacySecretRow(Org, Connector, SecretName, "enc:" + Plain, "v1")];
        connector ??= new ConnectorRefInfo(true, Canonical(Org, Connector));

        var deleter = new SpyDeleter(affected, deleteThrows);
        var log = new CapturingLogger();
        var retirer = new LegacySecretRetirer(
            new FakeRepo(rows, connector) { ThrowOnConnectorLookup = repoThrows },
            new FakeDecryptor(decryptThrows),
            new FakeVault(vaultValue, vaultThrows),
            deleter, Env, log);
        return (retirer, deleter, log);
    }

    // ── A. happy path ────────────────────────────────────────────────────────

    [Fact]
    public async Task MatchingVaultCredential_IsEligible_AndDeleted()
    {
        var (retirer, deleter, _) = Build();

        var report = await retirer.RunAsync(dryRun: false);

        report.RetiredCount.Should().Be(1);
        report.RefusedCount.Should().Be(0);
        deleter.Calls.Should().ContainSingle();
        deleter.Calls[0].Should().Be((Org, Connector, SecretName));
    }

    // ── B. dry run deletes nothing ───────────────────────────────────────────

    [Fact]
    public async Task DryRun_VerifiesButDeletesNothing()
    {
        var (retirer, deleter, _) = Build();

        var report = await retirer.RunAsync(dryRun: true);

        report.DryRun.Should().BeTrue();
        report.EligibleCount.Should().Be(1);
        report.RetiredCount.Should().Be(0);
        deleter.Calls.Should().BeEmpty("a dry run must never touch the database");
    }

    // ── C-H. refusal paths ───────────────────────────────────────────────────

    [Fact]
    public async Task ConnectorMissing_IsRefused()
    {
        var (retirer, deleter, _) = Build(connector: new ConnectorRefInfo(false, ""));
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedConnectorMissing);
        deleter.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task CanonicalReferenceMissing_IsRefused()
    {
        var (retirer, deleter, _) = Build(connector: new ConnectorRefInfo(true, ""));
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedReferenceMissing);
        deleter.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task LegacyShapedReference_IsRefused_NotTreatedAsCanonical()
    {
        var legacyRef = $"vault:secret/orqentra/{Org}/connectors/odoo";
        var (retirer, deleter, _) = Build(connector: new ConnectorRefInfo(true, legacyRef));

        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedReferenceNotCanonical);
        deleter.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ReferencePointingAtAnotherConnector_IsRefused()
    {
        var other = Guid.NewGuid();
        var (retirer, deleter, _) = Build(connector: new ConnectorRefInfo(true, Canonical(Org, other)));

        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedReferenceInvalid);
        deleter.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ReferenceForAnotherOrganization_IsRefused()
    {
        var otherOrg = Guid.NewGuid();
        var (retirer, deleter, _) = Build(connector: new ConnectorRefInfo(true, Canonical(otherOrg, Connector)));

        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedReferenceInvalid);
        deleter.Calls.Should().BeEmpty("a cross-tenant reference must never permit deletion");
    }

    [Fact]
    public async Task VaultSecretMissing_IsRefused()
    {
        var (retirer, deleter, _) = Build(vaultValue: null);
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedVaultSecretMissing);
        deleter.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task VaultUnavailable_IsRefused_FailClosed()
    {
        var (retirer, deleter, _) = Build(vaultThrows: true);
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedVaultUnavailable);
        deleter.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ValueMismatch_IsRefused()
    {
        var (retirer, deleter, _) = Build(vaultValue: "a-different-key");
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedValueMismatch);
        deleter.Calls.Should().BeEmpty("a credential that does not match Vault must never be destroyed");
    }

    [Fact]
    public async Task DecryptionFailure_IsRefused()
    {
        var (retirer, deleter, _) = Build(decryptThrows: true);
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedDecryptionFailed);
        deleter.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task DatabaseFailureDuringOwnershipLookup_IsRefused()
    {
        var (retirer, deleter, _) = Build(repoThrows: true);
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedOwnershipMismatch);
        deleter.Calls.Should().BeEmpty();
    }

    // ── J-K. delete-time safety ──────────────────────────────────────────────

    [Fact]
    public async Task UnexpectedAffectedRowCount_IsReportedAsRefused()
    {
        var (retirer, _, _) = Build(affected: 2);
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedDeleteAffectedRowCount);
        report.RetiredCount.Should().Be(0);
    }

    [Fact]
    public async Task ZeroAffectedRows_IsReportedAsRefused()
    {
        var (retirer, _, _) = Build(affected: 0);
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedDeleteAffectedRowCount);
    }

    [Fact]
    public async Task DatabaseFailureDuringDelete_LeavesRowReportedAsRefused()
    {
        var (retirer, _, _) = Build(deleteThrows: true);
        var report = await retirer.RunAsync(dryRun: false);

        report.Outcomes.Single().Status.Should().Be(RetirementStatus.RefusedDeleteAffectedRowCount);
        report.RetiredCount.Should().Be(0);
    }

    // ── all-or-nothing ───────────────────────────────────────────────────────

    [Fact]
    public async Task OneRefusedRow_AbortsTheEntireRun_NothingIsDeleted()
    {
        // Two rows: the second belongs to a connector whose reference will not resolve.
        var otherConnector = Guid.NewGuid();
        var rows = new List<LegacySecretRow>
        {
            new(Org, Connector,      SecretName, "enc:" + Plain, "v1"),
            new(Org, otherConnector, SecretName, "enc:" + Plain, "v1"),
        };
        // The single connector fixture only matches the canonical ref for `Connector`, so row 2
        // fails reference validation.
        var (retirer, deleter, _) = Build(rows: rows);

        var report = await retirer.RunAsync(dryRun: false);

        report.RetiredCount.Should().Be(0, "a partial retirement must never happen");
        deleter.Calls.Should().BeEmpty();
        report.RefusedCount.Should().BeGreaterThan(0);
    }

    // ── L. no secret leakage ─────────────────────────────────────────────────

    [Fact]
    public async Task NoSecretValueEverAppearsInLogsOrOutcomes()
    {
        var (retirer, _, log) = Build(vaultValue: "a-different-key");
        var report = await retirer.RunAsync(dryRun: false);

        var text = string.Join("\n", log.Lines) + string.Join("\n", report.Outcomes.Select(o => o.ToString()));

        text.Should().NotContain(Plain);
        text.Should().NotContain("a-different-key");
        text.Should().NotContain("enc:");
    }

    [Fact]
    public async Task RetirementNeverWritesToVault()
    {
        // FakeVault throws on Store/Delete; a passing happy-path run proves neither was called.
        var (retirer, _, _) = Build();
        var act = async () => await retirer.RunAsync(dryRun: false);
        await act.Should().NotThrowAsync();
    }
}
