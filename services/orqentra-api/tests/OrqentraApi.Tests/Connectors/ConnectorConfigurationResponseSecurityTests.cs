using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// STRUCTURAL disclosure guards for the D4 response contract.
///
/// The endpoint suite proves that no ACTUAL response carried a secret. That is necessary and not
/// sufficient: it can only cover the responses somebody thought to test, and "we do not populate
/// that property" is a promise about today's code rather than a property of the contract. These
/// tests assert the stronger thing — THE PROPERTY DOES NOT EXIST — so adding one is a compile-time
/// shape change that fails here, rather than a quiet regression that ships and waits for a body
/// nobody asserted on.
///
/// The walk is TRANSITIVE. A response type that is clean itself but exposes a nested type carrying a
/// credential reference would disclose exactly as much, so every reachable type is inspected.
/// </summary>
public sealed class ConnectorConfigurationResponseSecurityTests
{
    /// <summary>Every type this surface can serialise to a client, success or failure.</summary>
    private static readonly Type[] ResponseTypes =
    [
        typeof(ConnectorConfigurationSchemaResponse),
        typeof(ConnectorConfigurationFieldResponse),
        typeof(ConnectorConfigurationConstraintsResponse),
        typeof(ConnectorConfigurationResponse),
        typeof(ConnectorSecretStateResponse),
        typeof(ConnectorConfigurationWriteResponse),
    ];

    /// <summary>
    /// Property-name fragments that would mean a response is carrying credential material or a
    /// fencing coordinate. Matched case-insensitively on the CLR name AND the JSON name, because a
    /// [JsonPropertyName] can rename either into the other.
    /// </summary>
    private static readonly string[] ForbiddenNameFragments =
    [
        "secretvalue", "secret_value",
        "credentialref", "credential_ref",
        "vaultpath", "vault_path",
        "vaulttoken", "vault_token",
        "vaultversion", "vault_version",
        "baseversion", "base_version",
        "basline", "baseline",
        "mutationid", "mutation_id", "operationid", "operation_id",
        "coordinationtoken", "coordination_token",
        "secrethash", "secret_hash",
        "secretlength", "secret_length",
        "secretprefix", "secret_prefix",
        "plaintext", "apikey", "api_key", "password",
    ];

    /// <summary>Types that ARE credential or coordination material, whatever they are called.</summary>
    private static readonly Type[] ForbiddenTypes =
    [
        typeof(CredentialReference),
        typeof(ConnectorSecretMutationBaseline),
        typeof(ConnectorSecretFieldInput),      // the WRITE contract - it has a Value
        typeof(ConnectorSecretMutationState),   // carries the pending operation id
        typeof(SecretFieldChange),
    ];

    [Fact]
    public void NoResponseType_HasAPropertyNamedLikeCredentialOrCoordinationMaterial()
    {
        var offenders = new List<string>();

        foreach (var type in ReachableTypes())
        {
            foreach (var property in Properties(type))
            {
                var clrName = property.Name.ToLowerInvariant();
                var jsonName = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                    ?.ToLowerInvariant() ?? clrName;

                foreach (var fragment in ForbiddenNameFragments)
                {
                    if (clrName.Contains(fragment, StringComparison.Ordinal)
                        || jsonName.Contains(fragment, StringComparison.Ordinal))
                        offenders.Add($"{type.Name}.{property.Name}");
                }
            }
        }

        offenders.Should().BeEmpty(
            "a client can learn THAT a credential is configured and never what it is, where it is " +
            "stored, or which version of it a mutation was bound to");
    }

    [Fact]
    public void NoResponseType_ExposesACredentialOrCoordinationTYPE()
    {
        var offenders = new List<string>();

        foreach (var type in ReachableTypes())
        {
            foreach (var property in Properties(type))
            {
                var propertyType = Unwrap(property.PropertyType);
                if (ForbiddenTypes.Contains(propertyType))
                    offenders.Add($"{type.Name}.{property.Name} -> {propertyType.Name}");
            }
        }

        offenders.Should().BeEmpty(
            "renaming defeats a name check, so the TYPE is what matters: none of these may be " +
            "reachable from anything the API serialises");
    }

    /// <summary>
    /// The read contract's secret state must stay structurally incapable of carrying a value. Two
    /// properties, both harmless, and there is no third.
    /// </summary>
    [Fact]
    public void TheSecretStateResponse_HasExactlyKeyAndConfigured()
    {
        Properties(typeof(ConnectorSecretStateResponse))
            .Select(p => p.Name)
            .Should().BeEquivalentTo(["Key", "Configured"],
                "a value property here would be a credential in a read response, and there must be " +
                "nowhere for one to go");

        typeof(ConnectorSecretStateResponse).GetProperty("Configured")!.PropertyType
            .Should().Be(typeof(bool), "a boolean cannot carry a credential; a string could");
    }

    /// <summary>
    /// The failure payload must be STABLE-TYPED. A field whose JSON type varies between boolean and
    /// string by outcome forces every client to handle both, and the one that forgets misreads
    /// "unknown" as truthy.
    /// </summary>
    [Fact]
    public void TheWriteResponse_ReportsSecretApplicationAsAStringNotABoolean()
    {
        var property = typeof(ConnectorConfigurationWriteResponse)
            .GetProperty(nameof(ConnectorConfigurationWriteResponse.SecretApplicationStatus))!;

        property.PropertyType.Should().Be(typeof(string));
        property.GetCustomAttribute<JsonPropertyNameAttribute>()!.Name
            .Should().Be("secret_application_status");
    }

    [Fact]
    public void TheSecretApplicationVocabulary_IsSmallAndExplicit()
    {
        var vocabulary = typeof(ConnectorSecretApplicationStatus)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        vocabulary.Should().BeEquivalentTo(
            ["not_attempted", "not_applied", "applied", "unknown"],
            "a client branches on these, so the set must be closed and each member must mean " +
            "exactly one thing");
    }

    [Fact]
    public void TheSecretsStatusVocabulary_DistinguishesUnknownFromNotConfigured()
    {
        var vocabulary = typeof(ConnectorSecretsStatus)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        vocabulary.Should().BeEquivalentTo(
            ["available", "not_configured", "unavailable", "credential_reference_invalid",
             "recovery_required"],
            "collapsing 'we could not tell' into 'nothing is configured' would send an operator to " +
            "reconfigure a connector whose credential reference is merely corrupt");
    }

    /// <summary>
    /// Serialising a fully-populated instance of every response type must produce no forbidden JSON
    /// KEY. This catches a property that passes the name check under a CLR name but renames into a
    /// forbidden JSON name, and vice versa.
    /// </summary>
    [Fact]
    public void SerialisedResponseShapes_ContainNoForbiddenKey()
    {
        foreach (var type in ResponseTypes)
        {
            var json = JsonSerializer.Serialize(
                Activator.CreateInstance(type), type).ToLowerInvariant();

            foreach (var fragment in ForbiddenNameFragments)
                json.Should().NotContain(fragment, $"{type.Name} must not serialise '{fragment}'");
        }
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>Every type reachable from a response type, transitively.</summary>
    private static HashSet<Type> ReachableTypes()
    {
        var seen = new HashSet<Type>();
        var pending = new Stack<Type>(ResponseTypes);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current)) continue;

            foreach (var property in Properties(current))
            {
                var type = Unwrap(property.PropertyType);

                // Framework and primitive types cannot reach connector credentials, and walking
                // them would explode the search.
                if (type.Assembly != typeof(ConnectorConfigurationResponse).Assembly) continue;
                pending.Push(type);
            }
        }

        return seen;
    }

    private static PropertyInfo[] Properties(Type type)
        => type.GetProperties(BindingFlags.Public | BindingFlags.Instance);

    /// <summary>Unwraps nullables and collection element types, so a List&lt;Forbidden&gt; is seen.</summary>
    private static Type Unwrap(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null) return Unwrap(underlying);

        if (type.IsArray) return Unwrap(type.GetElementType()!);

        if (type.IsGenericType)
        {
            var arguments = type.GetGenericArguments();
            // The last argument is the value for a dictionary and the element for a sequence.
            if (arguments.Length > 0) return Unwrap(arguments[^1]);
        }

        return type;
    }
}
