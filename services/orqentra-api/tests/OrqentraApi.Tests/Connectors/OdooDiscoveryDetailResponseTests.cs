using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-B — the Odoo-only discovery-detail contract for the future
/// <c>GET /v1/connectors/{connectorId}/odoo/discovery-detail</c> route (not implemented yet).
///
/// These tests exist to keep the type honest about its own design constraints: exactly the four
/// approved fields, no escape hatches, and no reference from the generic framework namespaces —
/// the architectural property that makes it safe for a future second adapter to never touch this
/// type.
/// </summary>
public sealed class OdooDiscoveryDetailResponseTests
{
    [Fact]
    public void ContainsExactlyTheApprovedFourFields()
    {
        var properties = typeof(OdooDiscoveryDetailResponse).GetProperties().Select(p => p.Name).ToList();

        properties.Should().BeEquivalentTo(["OdooVersion", "ApiMode", "Timezone", "DateFormat"]);
    }

    [Fact]
    public void SerializesWithTheApprovedWireFieldNames()
    {
        var response = new OdooDiscoveryDetailResponse("17.0", "xmlrpc", "Asia/Dubai", "%Y-%m-%d");

        var json = JsonSerializer.Serialize(response);
        using var doc = JsonDocument.Parse(json);
        var fields = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();

        fields.Should().BeEquivalentTo(["odoo_version", "api_mode", "timezone", "date_format"]);
    }

    [Fact]
    public void AllFourFields_AreNullable()
    {
        // Matches OdooDiscoverySnapshot's existing nullability for the same four concepts — a
        // connector that has never completed discovery has none of them yet.
        var response = new OdooDiscoveryDetailResponse(null, null, null, null);

        response.OdooVersion.Should().BeNull();
        response.ApiMode.Should().BeNull();
        response.Timezone.Should().BeNull();
        response.DateFormat.Should().BeNull();
    }

    [Fact]
    public void CarriesNoDeadLegacyFieldsOrEscapeHatches()
    {
        var properties = typeof(OdooDiscoveryDetailResponse).GetProperties();

        var forbiddenNames = new[]
        {
            "modules", "syncplan", "domains", "modellist", "fieldlist",
            "modulesdetected", "synctype", "priority", "requiredfieldsavailable",
            "availablefields", "missingfields", "syncenabledrecommended",
        };

        foreach (var property in properties)
        {
            var normalized = property.Name.Replace("_", "", StringComparison.Ordinal);
            forbiddenNames.Should().NotContain(
                normalized.ToLowerInvariant(),
                $"{property.Name} looks like dead legacy detail the live UI never reads");
        }

        properties.Select(p => p.PropertyType).Should().NotContain(t =>
            t == typeof(object)
            || t == typeof(Dictionary<string, object>)
            || t == typeof(JsonElement)
            || (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>)
                && t.GetGenericArguments()[1] == typeof(object)));
    }

    [Fact]
    public void NoGenericFrameworkTypeReferencesTheOdooDetailResponse()
    {
        // The architectural property C+1's design depends on: a future second adapter's detail
        // contract must never be forced to share this type. Sweeping every public member in the
        // generic Framework/Framework.Reads namespaces for a reference to it makes that a structural
        // guarantee rather than a convention someone could quietly break.
        var frameworkAssembly = typeof(IConnectorAdapter).Assembly;
        var genericTypes = frameworkAssembly.GetTypes()
            .Where(t => t.IsPublic
                     && (t.Namespace == "OrqentraApi.Connectors.Framework"
                         || t.Namespace == "OrqentraApi.Connectors.Framework.Reads"));

        var offenders = new List<string>();

        foreach (var type in genericTypes)
        {
            var referencedTypes = type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => p.PropertyType)
                .Concat(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(m => !m.IsSpecialName)
                    .SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)));

            foreach (var referenced in referencedTypes)
            {
                var underlying = Nullable.GetUnderlyingType(referenced) ?? referenced;
                if (underlying == typeof(OdooDiscoveryDetailResponse))
                {
                    offenders.Add($"{type.Name}");
                }
            }
        }

        offenders.Should().BeEmpty(
            "the Odoo-specific discovery-detail contract must stay reachable only from Odoo-specific " +
            "code — no generic framework type may name it, directly or through a generic wrapper");
    }
}
