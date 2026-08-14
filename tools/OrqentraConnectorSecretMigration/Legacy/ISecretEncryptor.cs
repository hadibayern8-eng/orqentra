namespace OrqentraTools.ConnectorSecretMigration.Legacy;

/// <summary>
/// Symmetric encryption abstraction used by the secret store.
/// Callers pass plain text; implementations use a keyed algorithm (AES-GCM).
/// </summary>
public interface ISecretEncryptor
{
    string Encrypt(string plainText);
    string Decrypt(string cipherText);
}
