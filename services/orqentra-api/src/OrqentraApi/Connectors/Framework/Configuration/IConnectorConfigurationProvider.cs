namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>Whether a document is being validated for a NEW connector or a change to an existing one.</summary>
public enum ConnectorConfigurationValidationMode
{
    /// <summary>
    /// First configuration. A required secret must be supplied — there is nothing stored to retain.
    /// </summary>
    Create,

    /// <summary>
    /// Changing an already-configured connector. A required secret MAY be omitted, meaning "keep the
    /// stored one". Treating required as "must be re-sent on every write" would force a caller
    /// editing a URL to also re-type a credential it may not even possess.
    /// </summary>
    Update,
}

/// <summary>
/// Describes and validates the configuration one adapter requires.
///
/// SEPARATE FROM IConnectorAdapter ON PURPOSE. Execution and configuration are different
/// responsibilities with different lifetimes: an adapter runs tenant work and needs scoped
/// dependencies, whereas a definition is global immutable metadata. Folding these methods onto
/// IConnectorAdapter would have grown it toward a god interface and forced every adapter — including
/// ones with nothing to configure — to answer configuration questions.
///
/// A PROVIDER IS OPTIONAL. An adapter with no user-configurable fields simply has none, and the
/// ABSENCE of a provider is the authoritative signal. That is why no
/// <c>ConnectorCapabilities.Configure</c> flag exists: a flag would be a second truth source that
/// can contradict reality, the failure the Phase A capability model was designed to prevent.
///
/// WHAT A PROVIDER MUST NOT DO. It never touches a tenant connector row, never holds an
/// organization or connector id, never reads Vault, never executes connector operations, and never
/// writes anything. Describing a schema is answering "what does this adapter need?" — a question
/// with no tenant in it. Structural tests enforce this.
///
/// REGISTERED AS A SINGLETON: implementations are immutable global metadata with no per-request
/// state. See ConnectorConfigurationProviderResolver.
/// </summary>
public interface IConnectorConfigurationProvider
{
    /// <summary>
    /// The adapter this configures. Must equal <c>connectors.source_system</c> exactly (ordinal) —
    /// the same canonical identity Phase B established, so configuration and execution can never
    /// disagree about which adapter a connector belongs to.
    /// </summary>
    string SourceSystem { get; }

    /// <summary>
    /// The current schema. Stable for the process lifetime and safe to share: it is metadata about a
    /// connector TYPE, identical for every tenant and every instance.
    /// </summary>
    ConnectorConfigurationDefinition Definition { get; }

    /// <summary>
    /// LAYER 3 — adapter semantic validation, beyond what the schema can express: relationships
    /// between fields, combinations that parse but cannot work. Returns every problem found;
    /// an empty list means "no semantic objection".
    ///
    /// Runs only after layers 1 and 2 pass, and must NOT contact the external system — proving
    /// credentials actually authenticate is test-connection, a separate operation with side effects
    /// and latency that configuration validation must not acquire.
    /// </summary>
    IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
        ConnectorConfigurationDocument document,
        IReadOnlyList<ConnectorSecretFieldInput> secrets,
        ConnectorConfigurationValidationMode mode);
}
