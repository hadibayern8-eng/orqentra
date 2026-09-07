using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Framework.Reads;

/// <summary>
/// The decoded position of a history-page boundary: a versioned <c>(started_at, sync_run_id)</c>
/// pair matching the approved keyset ordering (<c>started_at DESC, sync_run_id DESC</c>).
///
/// This is domain-layer data, not the opaque wire string a client holds — see
/// <see cref="ConnectorHistoryCursorCodec"/> for the encoding between the two.
/// </summary>
public sealed record ConnectorHistoryCursor
{
    public required int Version { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required Guid SyncRunId { get; init; }
}

/// <summary>
/// Thrown when an opaque history cursor cannot be decoded — empty input, invalid Base64Url, invalid
/// JSON structure, an unsupported version, a malformed timestamp, or a malformed sync-run id.
///
/// Deliberately ONE exception type for every decode failure mode, matching the framework's existing
/// exception granularity (one type per CONCERN, not one per input shape) — the message names which
/// check failed. Layering is intentional: this type carries no HTTP status. C+1-C1's controller
/// maps any instance of it to 422 <c>VALIDATION_ERROR</c>, using the same convention the rest of the
/// connector framework already uses for caller input problems.
/// </summary>
public sealed class ConnectorHistoryCursorException : Exception
{
    public ConnectorHistoryCursorException(string message) : base(message) { }
}

/// <summary>
/// Encodes/decodes <see cref="ConnectorHistoryCursor"/> to and from the opaque string a client
/// holds. The cursor is NOT authentication material — it carries no secret, and its purpose is
/// stable pagination, not access control. Clients must not depend on its internal layout; the
/// version field exists precisely so that layout can change without breaking already-issued
/// cursors mid-flight (an unrecognised version fails closed rather than being misinterpreted).
///
/// Encoding is URL-safe Base64 (RFC 4648 §5) over a small JSON payload — no encryption, no new
/// external package. <see cref="Convert.ToBase64String(byte[])"/>/<see cref="Convert.FromBase64String"/>
/// already exist in the BCL; only the character substitution and padding trim/restore needed for
/// the URL-safe variant are implemented here.
/// </summary>
public static class ConnectorHistoryCursorCodec
{
    /// <summary>The only cursor payload version this codec currently understands.</summary>
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
    };

    private sealed record CursorPayload
    {
        [JsonPropertyName("v")] public int Version { get; init; }
        [JsonPropertyName("s")] public string? StartedAt { get; init; }
        [JsonPropertyName("i")] public string? SyncRunId { get; init; }
    }

    /// <summary>
    /// Produces the opaque wire string for <paramref name="cursor"/>. The timestamp is normalized to
    /// UTC and written in round-trip ("O") format so the exact instant survives the round trip,
    /// independent of what offset the caller constructed the cursor with.
    /// </summary>
    public static string Encode(ConnectorHistoryCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        var payload = new CursorPayload
        {
            Version = cursor.Version,
            StartedAt = cursor.StartedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            SyncRunId = cursor.SyncRunId.ToString(),
        };

        var json = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        return ToBase64Url(json);
    }

    /// <summary>
    /// Decodes an opaque wire cursor produced by <see cref="Encode"/>. Throws
    /// <see cref="ConnectorHistoryCursorException"/> for every invalid input — empty string,
    /// malformed Base64Url, malformed/incomplete JSON, an unsupported version, an unparsable
    /// timestamp, or a sync-run id that is not a UUID. Never returns a partially valid result.
    /// </summary>
    public static ConnectorHistoryCursor Decode(string cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            throw new ConnectorHistoryCursorException("Cursor must not be empty.");
        }

        var bytes = FromBase64Url(cursor)
            ?? throw new ConnectorHistoryCursorException("Cursor is not valid URL-safe Base64.");

        CursorPayload? payload;
        try
        {
            // System.Text.Json requires the ENTIRE input to be one valid JSON value by default —
            // trailing bytes after the object already fail here, so no separate check is needed.
            payload = JsonSerializer.Deserialize<CursorPayload>(bytes, JsonOptions);
        }
        catch (JsonException)
        {
            throw new ConnectorHistoryCursorException("Cursor payload is not valid JSON.");
        }

        if (payload is null)
        {
            throw new ConnectorHistoryCursorException("Cursor payload is empty.");
        }

        if (payload.Version != CurrentVersion)
        {
            throw new ConnectorHistoryCursorException(
                $"Cursor version {payload.Version} is not supported. Current version is {CurrentVersion}.");
        }

        if (string.IsNullOrEmpty(payload.StartedAt))
        {
            throw new ConnectorHistoryCursorException("Cursor is missing 'started_at'.");
        }

        if (!DateTimeOffset.TryParse(
                payload.StartedAt, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var startedAt))
        {
            throw new ConnectorHistoryCursorException("Cursor 'started_at' is not a valid timestamp.");
        }

        if (string.IsNullOrEmpty(payload.SyncRunId))
        {
            throw new ConnectorHistoryCursorException("Cursor is missing 'sync_run_id'.");
        }

        if (!Guid.TryParse(payload.SyncRunId, out var syncRunId))
        {
            throw new ConnectorHistoryCursorException("Cursor 'sync_run_id' is not a valid UUID.");
        }

        return new ConnectorHistoryCursor
        {
            Version = payload.Version,
            StartedAt = startedAt,
            SyncRunId = syncRunId,
        };
    }

    private static string ToBase64Url(byte[] bytes)
        => Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static byte[]? FromBase64Url(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        foreach (var c in value)
        {
            switch (c)
            {
                case '-': sb.Append('+'); break;
                case '_': sb.Append('/'); break;
                default: sb.Append(c); break;
            }
        }

        switch (sb.Length % 4)
        {
            case 0: break;
            case 2: sb.Append("=="); break;
            case 3: sb.Append('='); break;
            default: return null; // length % 4 == 1 is not producible by any valid Base64
        }

        try
        {
            return Convert.FromBase64String(sb.ToString());
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
