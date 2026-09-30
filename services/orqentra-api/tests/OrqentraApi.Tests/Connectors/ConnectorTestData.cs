using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Shared valid request builders for connector tests.
///
/// NOTE: no builder supplies credential_ref. Since D5-B registration DERIVES the canonical
/// reference from the connector's own identity, supplying one is a 422 — so a fixture that still
/// set it would fail every registration for a reason unrelated to what the test is about.
/// <see cref="WithCredentialRef"/> survives precisely to exercise that refusal.
/// </summary>
public static class ConnectorTestData
{
    /// <summary>
    /// A valid polling registration. <paramref name="connectorType"/> exists because registration now
    /// requires connector_type to EQUAL the adapter's own: a test adapter declaring another type
    /// (the suite's industrial WinCC stub) must be registered truthfully rather than as "erp".
    /// </summary>
    public static RegisterConnectorRequest ValidPollingRequest(
        string sourceSystem = "odoo", string connectorType = "erp") => new()
    {
        ConnectorType = connectorType,
        SourceSystem  = sourceSystem,
        AuthMethod    = "api_key",
        TransportMode = "polling",
        PollingIntervalSec = 60,
        EventTypeDefinitions =
        [
            new EventTypeDefinition
            {
                EventType          = "delivery_snapshot",
                DefaultCategory    = "operational",
                DefaultSubcategory = "inventory",
                DefaultSeverity    = "warning",
                DefaultAiTags      = ["inventory_risk"],
            }
        ],
        UesMapping = new()
        {
            ["inventory_threshold"] = new() { ["event_time"] = "$.write_date" }
        },
        RetryPolicy = new RetryPolicy
        {
            MaxRetries      = 3,
            BackoffStrategy = "exponential",
            DlqTopic        = "orqentra.dlq.connectors",
        },
        RateLimitPolicy = new RateLimitPolicy
        {
            MaxRequestsPerMinute = 60,
            BurstCeiling         = 10,
        },
        Version = "1.0.0",
    };

    public static RegisterConnectorRequest WithCredentialRef(string credentialRef) => new()
    {
        ConnectorType      = "erp",
        SourceSystem       = "odoo",
        AuthMethod         = "api_key",
        CredentialRef      = credentialRef,
        TransportMode      = "polling",
        PollingIntervalSec = 60,
        EventTypeDefinitions =
        [
            new EventTypeDefinition
            {
                EventType = "invoice_posted", DefaultCategory = "ops",
                DefaultSubcategory = "inv", DefaultSeverity = "info",
            }
        ],
        UesMapping      = new() { ["inv"] = new() { ["event_time"] = "$.date" } },
        RetryPolicy     = new RetryPolicy { MaxRetries = 1, BackoffStrategy = "linear", DlqTopic = "orqentra.dlq.c" },
        RateLimitPolicy = new RateLimitPolicy { MaxRequestsPerMinute = 60, BurstCeiling = 10 },
        Version         = "1.0.0",
    };

    public static RegisterConnectorRequest WithNoPollingInterval() => new()
    {
        ConnectorType        = "erp",
        SourceSystem         = "odoo",
        AuthMethod           = "api_key",
        TransportMode        = "polling",
        PollingIntervalSec   = null,          // intentionally omitted
        EventTypeDefinitions =
        [
            new EventTypeDefinition
            {
                EventType = "invoice_posted", DefaultCategory = "ops",
                DefaultSubcategory = "inv", DefaultSeverity = "info",
            }
        ],
        UesMapping      = new() { ["inv"] = new() { ["event_time"] = "$.date" } },
        RetryPolicy     = new RetryPolicy { MaxRetries = 1, BackoffStrategy = "linear", DlqTopic = "orqentra.dlq.c" },
        RateLimitPolicy = new RateLimitPolicy { MaxRequestsPerMinute = 60, BurstCeiling = 10 },
        Version         = "1.0.0",
    };

    public static RegisterConnectorRequest WithEmptyEventTypeDefinitions() => new()
    {
        ConnectorType        = "erp",
        SourceSystem         = "odoo",
        AuthMethod           = "api_key",
        TransportMode        = "polling",
        PollingIntervalSec   = 60,
        EventTypeDefinitions = [],            // intentionally empty
        UesMapping           = new(),
        RetryPolicy          = new RetryPolicy { MaxRetries = 1, BackoffStrategy = "linear", DlqTopic = "orqentra.dlq.c" },
        RateLimitPolicy      = new RateLimitPolicy { MaxRequestsPerMinute = 60, BurstCeiling = 10 },
        Version              = "1.0.0",
    };
}
