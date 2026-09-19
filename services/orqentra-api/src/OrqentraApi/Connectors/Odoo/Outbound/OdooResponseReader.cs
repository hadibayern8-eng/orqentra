using System.Buffers;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2b — A BOUNDED RESPONSE BODY, AND WHO OWNS ITS MEMORY.
///
/// The bytes live in a POOLED array, so the lease is the owner and the parser is a borrower: a
/// <see cref="System.Text.Json.JsonDocument"/> parsed from <see cref="Memory"/> keeps a reference to it and must
/// not outlive this lease. Every caller therefore disposes the lease only after it has fully projected what it
/// needs out of the parsed value.
///
/// THE BYTES ARE CLEARED ON RETURN. A response body carries tenant source records, metadata and authentication
/// answers; handing that memory back to a process-wide pool without wiping it would let the next renter read it.
/// </summary>
public sealed class OdooBoundedBody : IDisposable
{
    private readonly ArrayPool<byte> _pool;
    private byte[]? _buffer;

    internal OdooBoundedBody(ArrayPool<byte> pool, byte[] buffer, int length)
    {
        _pool = pool;
        _buffer = buffer;
        Length = length;
    }

    /// <summary>How many bytes of the body actually arrived.</summary>
    public int Length { get; }

    /// <summary>The body. Valid only until this lease is disposed.</summary>
    public ReadOnlyMemory<byte> Memory =>
        _buffer is { } buffer
            ? buffer.AsMemory(0, Length)
            : throw new ObjectDisposedException(nameof(OdooBoundedBody));

    /// <summary>A stream over the same bytes, for a parser that wants one. Valid only until disposal.</summary>
    public Stream OpenRead() =>
        _buffer is { } buffer
            ? new MemoryStream(buffer, 0, Length, writable: false)
            : throw new ObjectDisposedException(nameof(OdooBoundedBody));

    public void Dispose()
    {
        if (_buffer is not { } buffer) return;
        _buffer = null;
        // clearArray: the body held tenant data, and the next renter must not find it.
        _pool.Return(buffer, clearArray: true);
    }
}

/// <summary>
/// ITEM 11, O2b — READS A RESPONSE BODY UNDER A HARD CEILING, OR NOT AT ALL.
///
/// Two bounds, and the second is the one that matters: a declared <c>Content-Length</c> above the cap is refused
/// before a byte is read, and then the stream is read into at most cap + 1 bytes, which catches a chunked
/// response that declares nothing and a peer that lies about its length. NOTHING is allocated from the declared
/// length — a header claiming 4 GiB costs one comparison.
///
/// The caller passes its EXCHANGE DEADLINE token, so a body that stalls midway is ended by the same clock as the
/// request that started it.
/// </summary>
public static class OdooResponseReader
{
    /// <summary>
    /// The bounded body, or null when it exceeds <paramref name="maxBytes"/>. Exactly the cap is accepted; one
    /// byte more is not. The caller owns the returned lease and must dispose it after it has finished with any
    /// parser built over it.
    /// </summary>
    public static async Task<OdooBoundedBody?> ReadBoundedAsync(
        HttpResponseMessage response, int maxBytes, CancellationToken ct, ArrayPool<byte>? pool = null)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes) return null;

        var arrayPool = pool ?? ArrayPool<byte>.Shared;
        // cap + 1: the extra byte is the detector. A body of exactly maxBytes ends the loop at EOF; one more
        // fills the buffer and is refused.
        var buffer = arrayPool.Rent(maxBytes + 1);
        var total = 0;

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);

            while (total <= maxBytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total, (maxBytes + 1) - total), ct);
                if (read == 0) break;
                total += read;
            }
        }
        catch
        {
            arrayPool.Return(buffer, clearArray: true);
            throw;
        }

        if (total > maxBytes)
        {
            arrayPool.Return(buffer, clearArray: true);
            return null;
        }

        return new OdooBoundedBody(arrayPool, buffer, total);
    }
}
