using OrqentraApi.Secrets;
using OrqentraTools.ConnectorSecretMigration.Legacy;

namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>
/// Classifies a stored <c>credential_ref</c> against the trusted (environment, organization,
/// connector) triple using the SAME canonical/legacy rules as the runtime. It never constructs a
/// path from untrusted input and introduces no competing convention.
/// </summary>
public static class ReferenceClassifier
{
    public static ReferenceClassification Classify(
        string credentialRef, string environment, Guid organizationId, Guid connectorId)
    {
        if (string.IsNullOrEmpty(credentialRef))
            return ReferenceClassification.Empty;

        if (CredentialReference.IsLegacyOdooReference(credentialRef))
        {
            try
            {
                CredentialReference.FromLegacyOdooReference(
                    credentialRef, environment, organizationId, connectorId);
                return ReferenceClassification.Legacy;
            }
            catch (CredentialReferenceException)
            {
                return ReferenceClassification.Invalid; // legacy shape but org mismatch, etc.
            }
        }

        try
        {
            CredentialReference.Parse(credentialRef, environment, organizationId, connectorId);
            return ReferenceClassification.Canonical;
        }
        catch (CredentialReferenceException)
        {
            return ReferenceClassification.Invalid; // malformed / env/org/connector mismatch / unknown legacy
        }
    }
}
