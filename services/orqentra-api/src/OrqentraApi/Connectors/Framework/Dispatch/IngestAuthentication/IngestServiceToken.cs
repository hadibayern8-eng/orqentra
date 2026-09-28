using System.Diagnostics;
using System.Net.Http.Headers;

namespace OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

/// <summary>
/// ITEM 12, S4 — A SHORT-LIVED IAM SERVICE TOKEN FOR orqentra-ingest, HELD SO IT CANNOT BE PRINTED.
///
/// The raw token is bearer material. It is exposed through NO property: the only way to use it is
/// <see cref="ApplyTo"/>, which writes the <c>Authorization</c> header S5 will send. <see cref="ToString"/>
/// returns fixed text, the debugger shows fixed text, equality is reference equality (no generated member
/// compares or prints the value), and a JSON serializer finds nothing but the organization and expiry.
/// </summary>
[DebuggerDisplay("IngestServiceToken [redacted]")]
public sealed class IngestServiceToken
{
    private readonly string _value;

    public IngestServiceToken(string value, string organizationId, DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        ArgumentException.ThrowIfNullOrEmpty(organizationId);
        _value = value;
        OrganizationId = organizationId;
        ExpiresAt = expiresAt;
    }

    /// <summary>The canonical organization this token was requested for — its <c>org</c> claim.</summary>
    public string OrganizationId { get; }

    /// <summary>
    /// CONSERVATIVE expiry: the instant the IAM request STARTED plus IAM's <c>expiresIn</c>. The token's own
    /// <c>exp</c> is never earlier than this, because IAM stamps <c>iat</c> after receiving the request.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>Writes <c>Authorization: Bearer &lt;token&gt;</c>. The single use of the raw value.</summary>
    public void ApplyTo(HttpRequestHeaders headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        headers.Authorization = new AuthenticationHeaderValue("Bearer", _value);
    }

    public override string ToString() => "IngestServiceToken [redacted]";
}
