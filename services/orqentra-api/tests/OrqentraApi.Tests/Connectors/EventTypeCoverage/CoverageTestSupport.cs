using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// Runtime Event-Type H1b test support: the REAL coverage admission (never a stub that always admits — a rig that
/// faked coverage could prove a run the platform would refuse), over a health writer that records what it was told.
/// </summary>
public static class CoverageTestSupport
{
    /// <summary>The production admission over <paramref name="health"/> (a recording no-op writer by default).</summary>
    public static ConnectorEventTypeCoverageAdmission Admission(IConnectorHealthWriter? health = null)
        => new(health ?? new CoverageHealthRecorder(), NullLogger<ConnectorEventTypeCoverageAdmission>.Instance);

    /// <summary>The stored-column text for a list of definitions, as PostgreSQL's <c>::text</c> would render it.</summary>
    public static string? DeclarationJson(IEnumerable<EventTypeDefinition>? definitions)
        => definitions is null ? null : JsonSerializer.Serialize(definitions.Select(d => new { event_type = d.EventType }));

    /// <summary>
    /// The SMALLEST TRUTHFUL Odoo declaration for a frozen plan: exactly H1a's producible set for these models,
    /// each with the production catalog's own metadata. Derived, never hand-typed, so it cannot drift.
    /// </summary>
    public static List<EventTypeDefinition> OdooDefinitionsForPlan(params string[] plannedModels)
    {
        var producible = OrqentraApi.Connectors.Odoo.OdooProducibleEventTypes.ForFrozenPlan(plannedModels).Producible;
        if (!producible.IsDetermined) throw new System.ArgumentException("undeterminable plan", nameof(plannedModels));
        return OrqentraApi.Connectors.Odoo.Adapters.OdooEventTypes.All
            .Where(e => producible.EventTypes!.Contains(e.EventType))
            .Select(ToDefinition)
            .ToList();
    }

    /// <summary>
    /// The sale.order fallback plan (no usable discovery snapshot): exactly sale_order_created / _confirmed /
    /// _cancelled, from the sale.order adapter's own vocabulary.
    /// </summary>
    public static List<EventTypeDefinition> SaleOrderFallbackDefinitions() => OdooDefinitionsForPlan("sale.order");

    /// <summary>
    /// A valid Business Central connector's declaration: the REQUIRED minimum (both families). Registration refuses
    /// anything less; a single-stream connector over-declares, which is safe.
    /// </summary>
    public static List<EventTypeDefinition> BusinessCentralRequiredDefinitions()
        => OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralEventTypes.Declarable
            .Where(e => OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralEventTypes.Required.Contains(e.EventType))
            .Select(ToDefinition)
            .ToList();

    private static EventTypeDefinition ToDefinition(OrqentraApi.Connectors.Framework.DeclarableEventType e) => new()
    {
        EventType = e.EventType,
        DefaultCategory = e.DefaultCategory,
        DefaultSubcategory = e.DefaultSubcategory,
        DefaultSeverity = e.DefaultSeverity,
        DefaultAiTags = e.DefaultAiTags,
    };

    /// <summary>The stored-column text for bare identifiers.</summary>
    public static string DeclarationJson(params string[] eventTypes)
        => JsonSerializer.Serialize(eventTypes.Select(t => new { event_type = t }));
}

/// <summary>A health writer that only records — enough to prove "configuration fault, never source unreachable".</summary>
public sealed class CoverageHealthRecorder : IConnectorHealthWriter
{
    public ConcurrentQueue<(string Kind, string Message)> Calls { get; } = new();

    public Task<bool> RecordSourceReachableAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
    { Calls.Enqueue(("reachable", "")); return Task.FromResult(true); }

    public Task<bool> RecordSourceUnreachableAsync(string organizationId, Guid connectorId, string errorMessage, CancellationToken ct = default)
    { Calls.Enqueue(("unreachable", errorMessage)); return Task.FromResult(true); }

    public Task<bool> RecordConfigurationFaultAsync(string organizationId, Guid connectorId, string errorMessage, CancellationToken ct = default)
    { Calls.Enqueue(("configuration_fault", errorMessage)); return Task.FromResult(true); }

    public Task<bool> RecordSuccessfulSyncAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
    { Calls.Enqueue(("successful_sync", "")); return Task.FromResult(true); }
}
