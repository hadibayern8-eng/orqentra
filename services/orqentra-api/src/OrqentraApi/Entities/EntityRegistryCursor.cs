using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrqentraApi.Entities;

public enum EntityCursorKind
{
    Entity,
    Proposal,
}

/// <summary>
/// The decoded boundary of an entity-registry page: the <c>(created_at, id)</c> pair of the last item, matching the
/// frozen keyset ordering <c>created_at DESC, id DESC</c> (docs/05 "Step 13").
///
/// It carries NO organization. The tenant is always the validated token's <c>org</c> claim and RLS; a cursor only
/// says where a page ends, so even a cursor built from another tenant's row can select nothing outside the caller's
/// tenant.
/// </summary>
public sealed record EntityRegistryCursor(EntityCursorKind Kind, DateTimeOffset CreatedAt, string Id);

/// <summary>Any cursor that cannot be decoded for the list it was presented to. One type for every failure mode.</summary>
public sealed class EntityRegistryCursorException(string message) : Exception(message);

/// <summary>
/// The opaque wire form, following <c>ConnectorHistoryCursorCodec</c>: URL-safe Base64 over a small versioned JSON
/// payload. Not authentication material and not encrypted — its purpose is stable pagination.
///
/// STRICT: unknown members are refused (so a forged field such as an organization id can never be smuggled in and
/// silently ignored), the kind must match the list it is presented to, and the id must have that list's exact format.
/// </summary>
public static class EntityRegistryCursorCodec
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private sealed record Payload
    {
        [JsonPropertyName("v")] public int Version { get; init; }
        [JsonPropertyName("k")] public string? Kind { get; init; }
        [JsonPropertyName("c")] public string? CreatedAt { get; init; }
        [JsonPropertyName("i")] public string? Id { get; init; }
    }

    public static string Encode(EntityRegistryCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var payload = new Payload
        {
            Version = CurrentVersion,
            Kind = KindName(cursor.Kind),
            CreatedAt = cursor.CreatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            Id = cursor.Id,
        };
        return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static EntityRegistryCursor Decode(string cursor, EntityCursorKind expected)
    {
        if (string.IsNullOrEmpty(cursor) || cursor.Length > 512)
            throw new EntityRegistryCursorException("Cursor is empty or too long.");

        var bytes = FromBase64Url(cursor) ?? throw new EntityRegistryCursorException("Cursor is not valid URL-safe Base64.");

        Payload? payload;
        try { payload = JsonSerializer.Deserialize<Payload>(bytes, JsonOptions); }
        catch (JsonException) { throw new EntityRegistryCursorException("Cursor payload is not valid."); }

        if (payload is null || payload.Version != CurrentVersion)
            throw new EntityRegistryCursorException("Cursor version is not supported.");
        if (payload.Kind != KindName(expected))
            throw new EntityRegistryCursorException("Cursor does not belong to this list.");
        if (string.IsNullOrEmpty(payload.CreatedAt)
            || !DateTimeOffset.TryParseExact(payload.CreatedAt, "O", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var createdAt))
            throw new EntityRegistryCursorException("Cursor position is not valid.");

        var idOk = expected == EntityCursorKind.Entity
            ? EntityIdentifiers.IsCanonicalEntityId(payload.Id)
            : EntityIdentifiers.TryParseProposalId(payload.Id, out _);
        if (!idOk) throw new EntityRegistryCursorException("Cursor position is not valid.");

        return new EntityRegistryCursor(expected, createdAt, payload.Id!);
    }

    private static string KindName(EntityCursorKind kind) => kind == EntityCursorKind.Entity ? "entity" : "proposal";

    private static byte[]? FromBase64Url(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        foreach (var c in value)
        {
            if (c is '+' or '/' or '=') return null; // only the URL-safe alphabet, unpadded, as Encode produces
            sb.Append(c switch { '-' => '+', '_' => '/', _ => c });
        }
        switch (sb.Length % 4)
        {
            case 0: break;
            case 2: sb.Append("=="); break;
            case 3: sb.Append('='); break;
            default: return null;
        }
        try { return Convert.FromBase64String(sb.ToString()); }
        catch (FormatException) { return null; }
    }
}
