using OrqentraApi.Connectors.Framework.EventTypeCoverage;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// THE generic operational admission boundary — one reusable type for discovery, sync, backfill and
/// every future operational operation, for every source system.
///
/// This exists for the same reason the eligibility gate and the test-connection orchestrator do.
/// "Every source service should call the eligibility gate before executing" is a CONVENTION, and a
/// convention cannot be enforced by a compiler. The rejected alternative — injecting
/// <see cref="IConnectorExecutionEligibilityService{TConfiguration}"/> into each source service —
/// would have replaced one caller convention with another: a service that HOLDS the gate can simply
/// not call it, or call it and execute on the blocked branch anyway, and nothing in the build would
/// fail. Here the source cannot obtain an approved configuration by any other route.
///
/// THE ORDER IS THE SAFETY PROPERTY:
///
///   1. resolve OPERATIONAL eligibility        ← ONE ownership row read, inside the gate
///   2. blocked or not found -> return          ← the executor is never reached
///   3. ordinal source-identity check           ← before any source code runs
///   4. FREEZE the run plan                     ← read-only; no Vault, vendor, run row or mutation
///   5. DISABLED (D-SI-1)                       ← an emitting plan of a disabled connector is refused here
///                                                (409 CONNECTOR_DISABLED), from the flag read in step 1
///   6. EVENT-TYPE COVERAGE (Runtime H1b)       ← an emitting plan must be covered by the declaration
///                                                read in step 1, or the run is refused here (409)
///   7. run the source executor                 ← with the APPROVED configuration and the FROZEN request
///
/// There is no step 8. NOTHING IS RE-READ AFTER THE GATE — no second ownership read, no
/// configuration re-fetch, no post-execution compare-and-set. See the start-time admission note
/// below for why that is correct here and not merely convenient.
///
/// START-TIME ADMISSION, NOT A LIVE FENCE. Test-connection verification needed a post-test
/// compare-and-set because it writes <c>verified_configuration_revision</c> — a durable claim that a
/// specific epoch is PROVEN, and that claim is itself what unblocks all future execution, so a claim
/// written after the epoch moved would unblock work nobody proved. Operational execution writes no
/// such claim. Its durable outputs are observations: events genuinely fetched under the
/// configuration that was approved, counters, history rows, health, and a discovery snapshot
/// describing a source at a timestamp. The ONE claim-like write on those paths — a runtime detection
/// hint — is already compare-and-set bound to the revision it was observed for, by the source's own
/// narrow hint port. There is nothing left for a second fence to protect, so adding one would be
/// ceremony with no invariant behind it, and re-reading to build one would reintroduce the
/// two-row-version hazard the eligibility foundation exists to remove.
///
/// A CONFIGURATION CHANGE DURING EXECUTION DOES NOT ABORT THE RUN. It cannot be observed without a
/// second read, and it does not need to be: the connector becomes ineligible for the NEXT
/// operation, which is where admission belongs.
///
/// LIVE FOR EVERY ORDINARY ODOO OPERATION. Discovery, sync (including the scheduler, through the
/// shared sync funnel) and backfill all reach their executor only through this orchestrator. The Odoo
/// resolver's old <c>ResolveOperationalAsync</c> they once gated themselves through is RETIRED.
/// </summary>
public interface IConnectorOperationOrchestrator<TConfiguration, TRequest, TResult>
    where TConfiguration : class
{
    /// <summary>
    /// Admits or refuses one operational execution, and runs the source only if admitted.
    ///
    /// The executor is NOT a parameter, and that is the point — see the implementation's note.
    /// </summary>
    Task<ConnectorOperationalRun<TResult>> RunAsync(
        ConnectorExecutionContext context,
        TRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// Scoped and stateless: the tenant arrives per call and is never cached on the instance.
///
/// THE EXECUTOR IS COMPOSED, NOT PASSED, AND THAT IS THE WHOLE DESIGN. An earlier shape in the
/// eligibility foundation took the source builder as an ARGUMENT to each resolve call. The gate was
/// still correct and still not ENCAPSULATED: a consumer had to hold the builder in order to call the
/// gate, and anything holding a builder can call it directly. The same reasoning applies exactly
/// here — a <c>RunAsync(context, executor, request)</c> overload would oblige every consumer to hold
/// an executor, and an executor in a consumer's hands can be invoked with a configuration the
/// consumer built for itself. This type is closed over its configuration, request and result types
/// and owns the executor through construction, so the only thing a consumer can inject — and
/// therefore the only thing it can call — is the admission boundary itself.
///
/// PURE FRAMEWORK. It holds no source type, no secret store, no HTTP client, no repository, no audit
/// writer and no health writer, and it interprets neither <typeparamref name="TRequest"/> nor
/// <typeparamref name="TResult"/>. It owns exactly four things: eligibility, executor composition,
/// source-identity verification, and the blocked-versus-ran decision. Everything a source needs to
/// do lives below it, and everything an entry point owes its caller lives above it.
///
/// ONE OPEN GENERIC, NOT A REGISTRY AND NOT ONE ORCHESTRATOR PER OPERATION. Registered once as
/// <c>typeof(IConnectorOperationOrchestrator&lt;,,&gt;)</c>; each source adds one executor
/// registration per operation and nothing else. Nothing resolves executors by source system at
/// runtime, so there is no marker interface, no downcast, and no <c>object</c>, <c>dynamic</c>,
/// <c>Dictionary&lt;string, object&gt;</c> or <c>JsonElement</c> anywhere on the path.
/// </summary>
public sealed class ConnectorOperationOrchestrator<TConfiguration, TRequest, TResult>(
    IConnectorExecutionEligibilityService<TConfiguration> eligibility,
    IConnectorOperationExecutor<TConfiguration, TRequest, TResult> executor,
    IConnectorEventTypeCoverageAdmission coverage)
    : IConnectorOperationOrchestrator<TConfiguration, TRequest, TResult>
    where TConfiguration : class
{
    public async Task<ConnectorOperationalRun<TResult>> RunAsync(
        ConnectorExecutionContext context,
        TRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // ── THE GATE. ONE ownership row read happens inside it, and only there ────
        // OPERATIONAL intent: the full invariant including the one-way latch and revision equality.
        // The caller selects a legitimate OPERATION; it cannot assert that the invariant does not
        // apply to it, because there is no flag to assert it with.
        var resolution = await eligibility.ResolveOperationalAsync(context, ct);

        // ── REFUSED BY STATE. The executor is unreachable from here ───────────────
        // No Vault call, no network call, no health mutation, no history row, no snapshot, no
        // sync-state mutation and no audit action are performed by this layer on any refused path.
        // What a refusal should LOOK like to a caller is operation-specific and belongs to the thin
        // source-side mapper above this boundary, which is why only bounded data is returned here.
        if (resolution.Eligibility == ConnectorExecutionEligibility.NotFound)
            return ConnectorOperationalRun<TResult>.NotFound(resolution.Reason);

        if (!resolution.IsEligible || resolution.Configuration is null)
        {
            return ConnectorOperationalRun<TResult>.Blocked(
                // Blocked always carries a reason from the gate; the coalesce is a fail-safe that
                // keeps this total rather than a claim that the reason can be absent.
                resolution.BlockedReason ?? ConnectorExecutionBlockedReason.Unconfigured,
                resolution.Reason);
        }

        // ── SOURCE IDENTITY, EXACT AND ORDINAL, BEFORE ANY SOURCE CODE RUNS ───────
        // Compared against the PERSISTED source system carried on the resolution, which came from
        // the same row version the decision came from — so this costs no second read. No trim, no
        // case-fold, no alias: the same identity rule every other connector registry uses.
        //
        // A mismatch means the wrong closed generic was resolved for this connector — a COMPOSITION
        // fault, not a connector state. It therefore throws rather than inventing a blocked reason,
        // which would have to be given a wire value it must never have. Executing anyway would run
        // one source's logic against another source's instance, with that instance's credential.
        if (!string.Equals(executor.SourceSystem, resolution.SourceSystem, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"An operation executor for source system '{executor.SourceSystem}' was used for a " +
                $"connector whose persisted source system is '{resolution.SourceSystem}'.");
        }

        // ── FREEZE THE RUN PLAN (Runtime Event-Type H1b) ─────────────────────────
        // Read-only by contract: the executor resolves WHAT this run will execute (Odoo's discovery-derived
        // model set, a backfill's explicit entities, Business Central's enabled streams) and what that plan
        // can emit — no Vault, no vendor, no run row, no claim, no cursor. A read failure here THROWS: an
        // infrastructure fault is never turned into a coverage answer.
        var plan = await executor.FreezePlanAsync(context, resolution.Configuration, request, ct);

        // ── EVENT-TYPE COVERAGE, ONCE PER RUN, BEFORE ANY SOURCE WORK ───────────
        // The declaration was read by the gate in the SAME ownership-row read as every other admission fact.
        // An emitting plan whose producible types are not all declared is refused here, whole (D-H1-1),
        // with 409 CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE and a configuration fault — never a DLQ record.
        if (plan.Emits)
        {
            // ── D-SI-1: A DISABLED CONNECTOR CANNOT BEGIN A NEW EMITTING EXECUTION ──────────────
            // `enabled` came from the SAME ownership-row read as every other admission fact — no second read, no
            // cache, no caller-supplied value. Decided only now because whether the run EMITS is a property of the
            // frozen plan (backfill's reset_sync_state is non-emitting), and the freeze above is read-only. Before
            // coverage, Vault, the run row, the source and dispatch; Manual and Scheduled alike; no override exists.
            // The run is NOT re-checked after admission: a disable during a run affects only new admissions.
            if (!resolution.Enabled)
                throw new ConnectorDisabledException();

            await coverage.AdmitAsync(context, resolution.Declaration!, plan.Producible!, ct);
        }

        // ── ADMITTED. Only now may source code run, and only with the approved value ──
        // The configuration handed over is the EXACT instance the gate approved, and the request is the
        // FROZEN one coverage was decided on — never the caller's original, so the plan cannot be re-derived.
        var result = await executor.ExecuteAsync(context, resolution.Configuration, plan.Request, resolution.EventTypeFence!, ct);

        // ── OBSERVATIONAL COVERAGE OF THE NEXT RUN (Runtime Event-Type H1c) ──────────────────────────────────────
        // An executor whose result defines the NEXT normal run's plan (discovery) reports that plan; it is judged here,
        // PURELY, against the declaration this gate already read — no second read, no write, no health, no fence. It
        // never changes what this operation returns or whether it succeeded.
        EventTypeCoverageResult? nextRunCoverage = null;
        if (executor is IConnectorNextRunPlanReporter<TConfiguration, TResult> reporter
            && reporter.NextNormalRunPlan(resolution.Configuration, result) is { } nextPlan)
        {
            nextRunCoverage = EventTypeCoverageAuthority.Evaluate(resolution.Declaration!, nextPlan);
        }

        // No re-read. No post-execution compare-and-set. See the start-time admission note.
        return ConnectorOperationalRun<TResult>.Executed(result, nextRunCoverage);
    }
}
