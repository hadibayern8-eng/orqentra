namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Thrown when a required audit_log entry cannot be written.
///
/// Deliberately derives directly from <see cref="Exception"/> — not from
/// <see cref="KeyNotFoundException"/>, <see cref="ArgumentException"/>, or
/// <see cref="InvalidOperationException"/>, which the Odoo connector controller translates
/// into client/degraded responses. Keeping this type outside that set guarantees that an
/// audit-write failure cannot be silently converted into a successful or degraded operation
/// result; it propagates to the global exception handler as a server error.
/// </summary>
public sealed class AuditLogWriteException : Exception
{
    public AuditLogWriteException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
