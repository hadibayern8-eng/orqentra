using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// ONE source system's real work for ONE operational operation — discovery, sync or backfill — and
/// nothing else.
///
/// THIS INTERFACE OWNS NO ELIGIBILITY. It is invoked only after
/// <see cref="IConnectorExecutionEligibilityService{TConfiguration}"/> has satisfied the generic
/// invariant, it receives an ALREADY-APPROVED typed runtime configuration rather than a connector
/// id, and it holds no configuration repository — so it cannot re-open the decision, cannot perform
/// a second ownership read, and cannot mint a configuration of its own. An implementation that
/// wanted to run an ineligible connector has nothing to run it WITH.
///
/// THE FAILURE MODE OF FORGETTING IS "NOTHING RUNS", NOT "SOMETHING UNSAFE RUNS". That is the
/// difference between this and the rejected alternative, in which each source service injected the
/// eligibility gate and was trusted to call it: a service that holds the gate can decline to call it
/// and execute anyway. An executor cannot obtain a <typeparamref name="TConfiguration"/> except from
/// the orchestrator, so a mis-wired connector produces no execution rather than unadmitted
/// execution.
///
/// WHAT IT LEGITIMATELY OWNS: resolving the secret from Vault using the reference on the approved
/// configuration, performing the source's own external work, and persisting the source-owned
/// results, history and runtime detection hints that only the source knows how to write.
///
/// NOT A CONSUMER-FACING TYPE. A source service injects
/// <see cref="IConnectorOperationOrchestrator{TConfiguration, TRequest, TResult}"/>, NEVER an
/// executor: holding one is exactly what would let it skip the admission boundary by calling
/// <see cref="ExecuteAsync"/> with a configuration it built for itself. A structural guard forbids
/// any production consumer other than the orchestrator.
///
/// NO CONNECTOR RECORD CROSSES THIS BOUNDARY. <c>ConnectorRecord</c> carries broader persistence
/// state than source execution needs — including <c>ues_mapping</c>, which holds the frozen legacy
/// snapshot — and admitting it would create a second path from persistence state into source
/// execution and weaken what "already-approved typed runtime configuration" means. A source that
/// needs tenant-scoped persistence takes a NARROW capability port for it, the way
/// <c>IOdooRuntimeHintStore</c> already does.
///
/// LIVE. The production executors are <c>OdooDiscoveryExecutor</c>, <c>OdooSyncExecutor</c>,
/// <c>OdooBackfillExecutor</c>, <c>BusinessCentralDiscoveryExecutor</c> and <c>BusinessCentralSyncExecutor</c>; a
/// structural guard pins that exact set.
/// </summary>
/// <typeparam name="TConfiguration">The source's typed runtime configuration.</typeparam>
/// <typeparam name="TRequest">
/// The operation's already-validated inputs. Opaque to the framework: the orchestrator passes it
/// through untouched and never interprets it, so request validation stays ABOVE the gate where a
/// malformed request is still a 400 rather than becoming an eligibility answer.
/// </typeparam>
/// <typeparam name="TResult">
/// What the source produces. Deliberately the SOURCE's own result type rather than a generic
/// outcome: the still-live legacy routes return rich source-shaped DTOs verbatim, and forcing a
/// generic result here would either change those responses or leave those routes on a second
/// eligibility engine. Also opaque to the framework.
/// </typeparam>
public interface IConnectorOperationExecutor<TConfiguration, TRequest, TResult>
    where TConfiguration : class
{
    /// <summary>
    /// The adapter identity this executor serves. Compared ORDINALLY against the persisted
    /// <c>source_system</c> carried on the resolution before the executor is invoked, so a
    /// mis-registered closed generic fails loudly instead of executing one source's logic against
    /// another source's instance.
    /// </summary>
    string SourceSystem { get; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b — FREEZES what this run will execute and declares what it can emit. Called by the
    /// orchestrator exactly once, after eligibility and BEFORE <see cref="ExecuteAsync"/>.
    ///
    /// <para>
    /// READ-ONLY BY CONTRACT: no Vault read, no vendor or source call, no run row, no claim, no cursor or state
    /// mutation, no dispatch. It may read the plan inputs execution would read (for Odoo, the latest discovery
    /// snapshot) and must put everything the run needs into the returned frozen request, because that request —
    /// not the original — is what <see cref="ExecuteAsync"/> receives.
    /// </para>
    ///
    /// <para>
    /// REQUIRED OF EVERY EXECUTOR, SO FORGETTING IS A COMPILE ERROR. An operation that can dispatch a connector
    /// event returns <see cref="ConnectorRunPlan{TRequest}.Emitting"/> with its producible set; only an operation
    /// that dispatches nothing returns <see cref="ConnectorRunPlan{TRequest}.NonEmitting"/>. A permanent structural
    /// guard pins which executors are which.
    /// </para>
    /// </summary>
    Task<ConnectorRunPlan<TRequest>> FreezePlanAsync(
        ConnectorExecutionContext context,
        TConfiguration configuration,
        TRequest request,
        CancellationToken ct = default);

    /// <summary>
    /// Performs the source's real work for one operation.
    /// </summary>
    /// <param name="context">
    /// The already-trusted tenant context. Carried for tenant-scoped side effects the source
    /// legitimately owns and for nothing else — it must not be used to re-resolve which connector
    /// this is, and never to infer a tenant's sole instance for a source system.
    /// </param>
    /// <param name="configuration">
    /// ALREADY APPROVED by the generic operational invariant: no pending secret mutation, the
    /// one-way verification latch set, the verified epoch equal to the current one, the stored
    /// schema equal to the registered provider's, and a structurally valid credential reference —
    /// or a permitted source-managed fallback. The executor does not re-check any of it.
    /// </param>
    /// <param name="request">The operation's already-validated inputs.</param>
    /// <param name="fence">
    /// RUNTIME EVENT-TYPE H1c-F3 — the run's event-type fence, from the SAME ownership-row read as the declaration
    /// the run was coverage-admitted against, frozen for the whole run. REQUIRED, never optional and never
    /// defaulted: an emitting executor cannot dispatch without it, because the dispatcher requires it, and it must
    /// pass THIS value to every dispatch of the run — never re-read, never refreshed, never replaced on a retry or a
    /// later page. A non-emitting executor receives it too and must not use it: it has no dispatcher.
    /// </param>
    Task<TResult> ExecuteAsync(
        ConnectorExecutionContext context,
        TConfiguration configuration,
        TRequest request,
        ConnectorEventTypeFence fence,
        CancellationToken ct = default);
}
