namespace OrqentraApi.Secrets;

/// <summary>
/// Thrown when a stored or constructed <see cref="CredentialReference"/> is malformed, or
/// does not match the expected environment, organization, or connector. Derives directly from
/// <see cref="Exception"/> (not a narrower type) so it cannot be silently absorbed by existing
/// controller-level catch blocks for client/degraded responses.
///
/// The message never contains a secret value — only structural metadata (path shape, expected
/// vs. actual environment/organization/connector identifiers).
/// </summary>
public sealed class CredentialReferenceException : Exception
{
    public CredentialReferenceException(string message) : base(message) { }

    public CredentialReferenceException(string message, Exception innerException)
        : base(message, innerException) { }
}
