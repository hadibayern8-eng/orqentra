namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// The EXACT epoch a source connection test was performed against, captured BEFORE the network call
/// and used as the only input to the verification compare-and-set.
///
/// WHY THIS TYPE EXISTS AT ALL. The CAS takes four values, and the dangerous way to obtain them is
/// the obvious one: run the test, then read the connector and certify whatever is current. That
/// certifies a configuration nobody tested. A candidate minted from the SAME resolution that
/// produced the configuration about to be tested makes the safe order the only expressible one —
/// there is no constructor here that accepts "the latest revision", so there is nothing to write
/// that pattern WITH.
///
/// INTERNAL, AND NARROWLY CONSTRUCTED. A source-specific tester must never mint one: it could then
/// certify an epoch on its own terms, which is precisely the authority the generic layer keeps. The
/// only factory is <see cref="TryCreate{TConfiguration}"/>, it is internal to this framework, and it
/// returns null unless the resolution genuinely permits verification.
///
/// NOT A PERMISSION TOKEN FOR THE WRITE. Holding one does not make a write safe — the row may have
/// moved on while the network call ran, and it frequently will. It guarantees only that the
/// ARGUMENTS are the tested ones. The database compare-and-set remains the fence, and it is the only
/// thing that can see a change that happened after this candidate was minted.
/// </summary>
internal sealed record ConnectorVerificationCandidate
{
    private ConnectorVerificationCandidate() { }

    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }

    /// <summary>The epoch that was TESTED. Never "the epoch that is current now".</summary>
    public required long ConfigurationRevision { get; init; }

    /// <summary>Non-null by construction: a resolution without one can never produce a candidate.</summary>
    public required int ConfigurationSchemaVersion { get; init; }

    /// <summary>
    /// Mints a candidate, or returns null when this resolution must not lead to a verification.
    ///
    /// Null for every case that must certify nothing:
    ///   - the resolution is not eligible (blocked, or not found);
    ///   - <c>CanVerify</c> is false — a source-managed fallback has no epoch to certify, which is
    ///     what stops an ordinary test transferring ownership away from it;
    ///   - no schema version is stored, so there is nothing to compare against;
    ///   - the context carries no connector id, which the generic layer never infers.
    ///
    /// Returning null rather than throwing is deliberate: "this test may not verify anything" is a
    /// legitimate, common outcome (every legacy-owned connector), not an error.
    /// </summary>
    internal static ConnectorVerificationCandidate? TryCreate<TConfiguration>(
        ConnectorExecutionContext context,
        ConnectorExecutionResolution<TConfiguration> resolution)
        where TConfiguration : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(resolution);

        if (!resolution.IsEligible) return null;
        if (!resolution.CanVerify) return null;
        if (resolution.ConfigurationSchemaVersion is not { } schemaVersion) return null;
        if (context.ConnectorId is not { } connectorId) return null;

        return new ConnectorVerificationCandidate
        {
            OrganizationId = context.OrganizationId,
            ConnectorId = connectorId,
            ConfigurationRevision = resolution.ConfigurationRevision,
            ConfigurationSchemaVersion = schemaVersion,
        };
    }
}
