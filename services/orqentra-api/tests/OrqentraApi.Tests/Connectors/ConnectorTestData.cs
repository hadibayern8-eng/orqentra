using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>Shared valid request builders for connector tests.</summary>
public static class ConnectorTestData
{
    public static RegisterConnectorRequest ValidPollingRequest(string sourceSystem = "odoo") => new()
    {
        ConnectorType = "erp",
        SourceSystem  = sourceSystem,
        AuthMethod    = "api_key",
        CredentialRef = $"vault:secret/orqentra/test-org/connectors/{sourceSystem}",
        TransportMode = "polling",
        PollingIntervalSec = 60,
        EventTypeDefinitions =
        [
            new EventTypeDefinition
            {
                EventType          = "inventory_threshold",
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
                EventType = "inv", DefaultCategory = "ops",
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
        CredentialRef        = "vault:secret/orqentra/test-org/connectors/odoo",
        TransportMode        = "polling",
        PollingIntervalSec   = null,          // intentionally omitted
        EventTypeDefinitions =
        [
            new EventTypeDefinition
            {
                EventType = "inv", DefaultCategory = "ops",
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
        CredentialRef        = "vault:secret/orqentra/test-org/connectors/odoo",
        TransportMode        = "polling",
        PollingIntervalSec   = 60,
        EventTypeDefinitions = [],            // intentionally empty
        UesMapping           = new(),
        RetryPolicy          = new RetryPolicy { MaxRetries = 1, BackoffStrategy = "linear", DlqTopic = "orqentra.dlq.c" },
        RateLimitPolicy      = new RateLimitPolicy { MaxRequestsPerMinute = 60, BurstCeiling = 10 },
        Version              = "1.0.0",
    };
}
