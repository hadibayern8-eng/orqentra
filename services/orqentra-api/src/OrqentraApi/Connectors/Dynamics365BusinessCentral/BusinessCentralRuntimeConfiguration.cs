using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central's typed runtime configuration: the APPROVED, NON-SECRET facts an execution may
/// use, projected from one ownership row by <see cref="BusinessCentralRuntimeConfigurationBuilder"/>.
///
/// WHAT IS ABSENT IS THE POINT. There is no client secret, no access token, no refresh token, no
/// Vault value, no customer-supplied URL and no connector record — asserted structurally. The
/// credential travels only as a <see cref="Secrets.CredentialReference"/>: a Vault LOCATION, which the
/// future network slice resolves per operation and never persists.
///
/// The identifiers are typed <see cref="Guid"/> rather than strings, so a value that survived both
/// validations cannot be re-interpreted downstream; each round-trips to its canonical lowercase form.
/// </summary>
public sealed record BusinessCentralRuntimeConfiguration
{
    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }

    public required Guid EntraTenantId { get; init; }
    public required Guid ClientId { get; init; }
    public required string EnvironmentName { get; init; }
    public required Guid CompanyId { get; init; }

    public required bool SyncSalesOrders { get; init; }
    public required bool SyncInventoryLedgerEntries { get; init; }
    public required int InitialLookbackDays { get; init; }

    /// <summary>A reference to where the client secret lives. Never the secret.</summary>
    public required CredentialReference CredentialReference { get; init; }

    /// <summary>The configuration epoch these facts were approved at.</summary>
    public required long ConfigurationRevision { get; init; }
}
