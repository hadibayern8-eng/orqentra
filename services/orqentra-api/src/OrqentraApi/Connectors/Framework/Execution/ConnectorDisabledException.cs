namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// D-SI-1 — a NEW EMITTING execution (sync, or a rebuild / force-republish backfill, dry run included) was refused at
/// admission because the connector's <c>enabled</c> is <c>false</c>: before coverage, Vault, the run row, any source
/// call and any dispatch. HTTP 409 <c>CONNECTOR_DISABLED</c>; the scheduler records it as <c>SKIPPED_BY_ADMISSION</c>
/// with reason <c>connector_disabled</c>.
///
/// Deliberately NOT an <see cref="InvalidOperationException"/> or an <see cref="ArgumentException"/>: the legacy
/// backfill route turns those into 400 <c>BACKFILL_FAILED</c> / <c>INVALID_MODE</c>, and the global filter's generic
/// <c>CONFLICT</c> would relabel it. The message is fixed: nothing about the connector beyond "disabled".
/// </summary>
public sealed class ConnectorDisabledException : Exception
{
    public const string Code = "CONNECTOR_DISABLED";

    /// <summary>The closed scheduler skip reason.</summary>
    public const string SkipReason = "connector_disabled";

    public const string SafeMessage = "This connector is disabled. Enable it before running a sync or backfill.";

    public ConnectorDisabledException() : base(SafeMessage) { }

    public string ErrorCode => Code;
}
