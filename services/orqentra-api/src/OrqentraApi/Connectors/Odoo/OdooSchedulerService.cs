using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Connectors.Scheduling;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>What one scheduler tick did. Closed categories only — never configuration, credentials or exception text.</summary>
public enum SchedulerTickOutcome
{
    /// <summary>Polling is disabled, or the scheduler identity is not verified: nothing was attempted.</summary>
    NotRunning,

    /// <summary>Another instance holds the leader lock. Normal multi-replica behavior; nothing was enumerated.</summary>
    NotLeader,

    /// <summary>Leader: the fleet was enumerated and every candidate was handed to the shared funnel.</summary>
    Completed,

    /// <summary>The scheduler identity, the leader connection or the fleet read failed. NEVER an empty fleet.</summary>
    InfrastructureFailed,

    /// <summary>Shutdown: no candidate was started after cancellation was observed.</summary>
    Cancelled,
}

/// <summary>What happened to one candidate. <c>STARTED</c> means the shared funnel admitted and ran it.</summary>
public enum SchedulerCandidateOutcome
{
    Started,
    SkippedByAdmission,
    Disappeared,
    Overlap,
    SourceFailed,
}

public sealed record SchedulerCandidateReport(
    Guid OrganizationId, Guid ConnectorId, SchedulerCandidateOutcome Outcome, string? Reason = null);

public sealed record SchedulerTickReport(
    SchedulerTickOutcome Outcome, IReadOnlyList<SchedulerCandidateReport> Candidates, string? Reason = null)
{
    internal static SchedulerTickReport Of(SchedulerTickOutcome outcome, string? reason = null) => new(outcome, [], reason);
}

/// <summary>
/// The Odoo background scheduler (Connector Scheduler Identity, SI-3).
///
/// POLLING OFF IS FREE. With <c>Odoo:PollingEnabled = false</c> (the committed default) this service reads no
/// <c>ConnectionStrings:Scheduler</c>, builds no data source, opens no connection, takes no lock and never ticks; manual
/// API traffic needs nothing from it.
///
/// POLLING ON, FAIL CLOSED. It builds the DEDICATED <c>orqentra_scheduler</c> authority — which is NOT in the container —
/// and proves the login and its exact SI-1 posture before the first tick. A missing, wrong or drifted identity refuses
/// the scheduler (readiness reports it; Polling is not advertised) while the API keeps serving. No fallback identity.
///
/// ONE TICK = ONE LEADER CONNECTION. A session-level advisory try-lock (SchedulerDatabaseContract) on one scheduler connection; a replica
/// that does not get it skips the whole tick (<see cref="SchedulerTickOutcome.NotLeader"/>) without enumerating. The
/// leader re-proves its posture on that connection, enumerates (identities only), and then processes EVERY candidate
/// SEQUENTIALLY, re-checking before each one that its session still holds the lock — a lost connection stops the tick
/// and no further candidate starts. The lock is released (and the unpooled connection closed) in <c>finally</c>, only
/// after every candidate has finished.
///
/// AUTHORITY ENDS AT THE IDENTITY PAIR. Each candidate re-enters the ordinary tenant-scoped funnel —
/// <c>IOdooConnectorService.SyncNowAsync</c> with a System context for THAT organization and connector and
/// <see cref="ConnectorSyncTrigger.Scheduled"/>, minted here and nowhere else. H1b is the sole admission authority
/// (binding, state, D-SI-1 disabled, coverage), then the lock, Vault, the run row, the source and dispatch. This service
/// holds no secret store, eligibility service, executor, dispatcher or configuration resolver.
/// </summary>
public sealed class OdooSchedulerService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly OdooPollingOptions _options;
    private readonly SchedulerRuntimeStatus _status;
    private readonly ILogger<OdooSchedulerService> _logger;
    private readonly Func<SchedulerAuthorityCreation> _authorityFactory;
    private ISchedulerFleetAuthority? _authority;

    public readonly ConcurrentDictionary<Guid, byte> ActiveSyncs = new();

    /// <summary>Production: the authority comes from <c>ConnectionStrings:Scheduler</c>, read only when polling is on.</summary>
    public OdooSchedulerService(
        IServiceScopeFactory scopeFactory,
        IOptions<OdooPollingOptions> options,
        IConfiguration configuration,
        SchedulerRuntimeStatus status,
        ILogger<OdooSchedulerService> logger)
        : this(scopeFactory, options, status, logger, () => PostgresSchedulerFleetAuthority.Create(configuration))
    {
    }

    /// <summary>The authority factory is the one seam: tests supply a disposable-database or fake authority.</summary>
    public OdooSchedulerService(
        IServiceScopeFactory scopeFactory,
        IOptions<OdooPollingOptions> options,
        SchedulerRuntimeStatus status,
        ILogger<OdooSchedulerService> logger,
        Func<SchedulerAuthorityCreation> authorityFactory)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _status = status;
        _logger = logger;
        _authorityFactory = authorityFactory;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await InitializeAsync(stoppingToken))
            return;

        var interval = TimeSpan.FromMinutes(_options.PollingIntervalMinutes);
        _logger.LogInformation("Odoo scheduler started — interval={Interval}", interval);

        try
        {
            // Brief startup delay so the API is fully initialized before the first tick.
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await TickAsync(stoppingToken);
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>
    /// Polling off → <see cref="SchedulerRuntimeState.Disabled"/>, and NOTHING is built or opened. Polling on → build the
    /// dedicated authority and prove it; true only when verified. Idempotent once verified.
    /// </summary>
    public async Task<bool> InitializeAsync(CancellationToken ct)
    {
        if (!_options.PollingEnabled)
        {
            _status.MarkDisabled();
            _logger.LogInformation(
                "Odoo scheduler disabled (Odoo:PollingEnabled = false). The scheduler identity is not used.");
            return false;
        }

        if (_authority is not null && _status.State == SchedulerRuntimeState.Verified)
            return true;

        _status.MarkPending();
        var creation = _authorityFactory();
        if (creation.Authority is null)
        {
            _status.MarkRefused(creation.Reason ?? SchedulerReasons.NotConfigured);
            _logger.LogError(
                "Odoo scheduler REFUSED: the orqentra_scheduler identity is not usable reason={Reason}. " +
                "No scheduled sync will run and no other identity is used in its place.", _status.Reason);
            return false;
        }

        var verification = await creation.Authority.VerifyAsync(ct);
        if (!verification.Verified)
        {
            await creation.Authority.DisposeAsync();
            _status.MarkRefused(verification.Reason ?? SchedulerReasons.QueryFailed);
            _logger.LogError(
                "Odoo scheduler REFUSED: the orqentra_scheduler identity did not verify reason={Reason}. " +
                "No scheduled sync will run and no other identity is used in its place.", _status.Reason);
            return false;
        }

        _authority = creation.Authority;
        _status.MarkVerified();
        _logger.LogInformation("Odoo scheduler identity verified (orqentra_scheduler, exact SI-1 posture)");
        return true;
    }

    public async Task<SchedulerTickReport> TickAsync(CancellationToken ct)
    {
        var authority = _authority;
        if (!_options.PollingEnabled || authority is null || _status.State == SchedulerRuntimeState.Disabled)
            return SchedulerTickReport.Of(SchedulerTickOutcome.NotRunning);

        if (ct.IsCancellationRequested)
            return SchedulerTickReport.Of(SchedulerTickOutcome.Cancelled);

        ISchedulerLeadership? leadership;
        try
        {
            leadership = await authority.TryAcquireLeadershipAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return SchedulerTickReport.Of(SchedulerTickOutcome.Cancelled);
        }
        catch (Exception)
        {
            // O2c: no exception object — Npgsql text belongs to the driver, not to this log.
            _status.MarkRefused(SchedulerReasons.Unreachable);
            _logger.LogError("Odoo scheduler tick INFRASTRUCTURE_FAILED stage=leader_lock");
            return SchedulerTickReport.Of(SchedulerTickOutcome.InfrastructureFailed, "leader_lock");
        }

        if (leadership is null)
        {
            _logger.LogDebug("Odoo scheduler tick OVERLAP: another instance leads this tick");
            return SchedulerTickReport.Of(SchedulerTickOutcome.NotLeader);
        }

        await using (leadership)
        {
            var posture = await leadership.VerifyAsync(ct);
            if (!posture.Verified)
            {
                _status.MarkRefused(posture.Reason ?? SchedulerReasons.PostureMismatch);
                _logger.LogError("Odoo scheduler tick INFRASTRUCTURE_FAILED stage=posture reason={Reason}", _status.Reason);
                return SchedulerTickReport.Of(SchedulerTickOutcome.InfrastructureFailed, "posture");
            }
            _status.MarkVerified();

            IReadOnlyList<SchedulerCandidate> candidates;
            try
            {
                candidates = await leadership.EnumerateOdooCandidatesAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return SchedulerTickReport.Of(SchedulerTickOutcome.Cancelled);
            }
            catch (Exception)
            {
                // NEVER "0 connectors": a failed read is a failed tick. No connector health is touched.
                _logger.LogError("Odoo scheduler tick INFRASTRUCTURE_FAILED stage=enumeration");
                return SchedulerTickReport.Of(SchedulerTickOutcome.InfrastructureFailed, "enumeration");
            }

            _logger.LogInformation("Odoo scheduler tick ENUMERATED count={Count}", candidates.Count);

            var reports = new List<SchedulerCandidateReport>(candidates.Count);
            foreach (var candidate in candidates)
            {
                if (ct.IsCancellationRequested)
                    return new SchedulerTickReport(SchedulerTickOutcome.Cancelled, reports);

                try
                {
                    // The leader connection must still hold the lock BEFORE anything else starts. A lost connection
                    // ends the tick here: no reacquisition, no resumption from an uncertain position.
                    await leadership.EnsureLeadershipHeldAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return new SchedulerTickReport(SchedulerTickOutcome.Cancelled, reports);
                }
                catch (Exception)
                {
                    _logger.LogError("Odoo scheduler tick INFRASTRUCTURE_FAILED stage=leadership started={Started}", reports.Count);
                    return new SchedulerTickReport(SchedulerTickOutcome.InfrastructureFailed, reports, "leadership");
                }

                var report = await RunCandidateAsync(candidate, ct);
                reports.Add(report);
                if (report.Reason == "cancelled")
                    return new SchedulerTickReport(SchedulerTickOutcome.Cancelled, reports);
            }

            return new SchedulerTickReport(SchedulerTickOutcome.Completed, reports);
        }
    }

    private async Task<SchedulerCandidateReport> RunCandidateAsync(SchedulerCandidate candidate, CancellationToken ct)
    {
        var connectorId = candidate.ConnectorId;
        var organizationId = candidate.OrganizationId.ToString("D");

        // Overlap within this service (a tick that outlived the interval).
        if (!ActiveSyncs.TryAdd(connectorId, 0))
            return Report(candidate, SchedulerCandidateOutcome.Overlap, "already_running");

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<IOdooConnectorService>();

            // THE TRUSTED HAND-OFF: the organization and connector come only from the scheduler's own read; the System
            // context has no actor; the tenant binding is RE-PROVEN by H1b's tenant-scoped ownership read below.
            var context = ConnectorExecutionContext.ForOrganization(
                organizationId, connectorId, actorUserId: null, provenance: ConnectorRequestProvenance.System);

            // Scheduled is minted HERE and is the only trigger this service can produce.
            var result = await svc.SyncNowAsync(
                context, new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Scheduled }, ct);

            if (result.BlockedReason is { } blocked)
                return Report(candidate, SchedulerCandidateOutcome.SkippedByAdmission, blocked);
            if (string.Equals(result.Status, "skipped", StringComparison.Ordinal))
                return Report(candidate, SchedulerCandidateOutcome.Overlap, "already_running");
            if (string.Equals(result.Status, "failed", StringComparison.Ordinal))
                return Report(candidate, SchedulerCandidateOutcome.SourceFailed, "run_failed");
            return Report(candidate, SchedulerCandidateOutcome.Started, result.Status);
        }
        catch (ConnectorDisabledException)
        {
            // D-SI-1: disabled after enumeration (or never re-enabled). Refused by H1b before Vault, run row, source or
            // dispatch. A skip, not a failure: no health, no error.
            return Report(candidate, SchedulerCandidateOutcome.SkippedByAdmission, ConnectorDisabledException.SkipReason);
        }
        catch (ConnectorEventTypeCoverageIncompleteException)
        {
            return Report(candidate, SchedulerCandidateOutcome.SkippedByAdmission, "coverage_incomplete");
        }
        catch (KeyNotFoundException)
        {
            // Deleted between enumeration and admission (D-SI-3). Nothing ran for it.
            return Report(candidate, SchedulerCandidateOutcome.Disappeared, "not_found");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown, not a source failure: reported without an error log, and the tick stops here.
            return new SchedulerCandidateReport(candidate.OrganizationId, candidate.ConnectorId,
                SchedulerCandidateOutcome.SourceFailed, "cancelled");
        }
        // O2c: NO EXCEPTION OBJECT. It wraps the entire per-connector execution, so it can receive any exception the
        // sync path produces; only the closed failure kind is logged.
        catch (Exception ex)
        {
            return Report(candidate, SchedulerCandidateOutcome.SourceFailed, OdooFailure.FromException(ex).Kind.ToString());
        }
        finally
        {
            ActiveSyncs.TryRemove(connectorId, out _);
        }
    }

    private SchedulerCandidateReport Report(SchedulerCandidate candidate, SchedulerCandidateOutcome outcome, string? reason)
    {
        // Safe operational facts only: ids, closed outcome, closed reason.
        if (outcome is SchedulerCandidateOutcome.SourceFailed)
            _logger.LogError(
                "Odoo scheduler candidate {Outcome} connector_id={ConnectorId} org={OrgId} reason={Reason}",
                "SOURCE_FAILED", candidate.ConnectorId, candidate.OrganizationId, reason);
        else
            _logger.LogInformation(
                "Odoo scheduler candidate {Outcome} connector_id={ConnectorId} org={OrgId} reason={Reason}",
                OutcomeLabel(outcome), candidate.ConnectorId, candidate.OrganizationId, reason);
        return new SchedulerCandidateReport(candidate.OrganizationId, candidate.ConnectorId, outcome, reason);
    }

    private static string OutcomeLabel(SchedulerCandidateOutcome outcome) => outcome switch
    {
        SchedulerCandidateOutcome.Started => "STARTED",
        SchedulerCandidateOutcome.SkippedByAdmission => "SKIPPED_BY_ADMISSION",
        SchedulerCandidateOutcome.Disappeared => "DISAPPEARED",
        SchedulerCandidateOutcome.Overlap => "OVERLAP",
        _ => "SOURCE_FAILED",
    };

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (_authority is { } authority)
        {
            _authority = null;
            await authority.DisposeAsync();
        }
    }
}
