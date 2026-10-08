using System.Text.RegularExpressions;

namespace OrqentraApi.Entities;

/// <summary>
/// The entity registry read / review contract (Build Order Step 13, S13-6; docs/05_API_SPEC.md → "Step 13", docs/03
/// D-S13-3 / D-S13-8 / D-S13-17). The resolver alone creates entities, aliases and proposals; this surface only reads
/// them and decides pending proposals.
///
/// WHAT NEVER CROSSES THIS BOUNDARY: <c>entity_aliases.subject_evidence_digest</c> and
/// <c>entity_merge_proposals.evidence_fingerprint</c> are not even granted to <c>orqentra_api</c>;
/// <c>subject_alias_id</c> is read inside the approval transaction (the D-S13-17 lock order) and never returned.
/// </summary>
public static class EntityIdentifiers
{
    /// <summary>The frozen canonical id format (V044 <c>entity_canonical_id_format_check</c>): <c>ent_</c> + lowercase UUID.</summary>
    private static readonly Regex CanonicalId = new(
        "^ent_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    /// <summary>A proposal id: the canonical lowercase hyphenated UUID, nothing else (no braces, no upper case).</summary>
    private static readonly Regex ProposalId = new(
        "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// True only for a canonical id the database could hold. Anything else — including a historical
    /// <c>ent_proposed_*</c> placeholder, an upper-case id or the literal <c>proposals</c> — is answered exactly like an
    /// unknown id, without a database lookup.
    /// </summary>
    public static bool IsCanonicalEntityId(string? value) => value is not null && CanonicalId.IsMatch(value);

    public static bool TryParseProposalId(string? value, out Guid id)
    {
        id = Guid.Empty;
        return value is not null && ProposalId.IsMatch(value) && Guid.TryParse(value, out id);
    }
}

/// <summary>The closed vocabularies the public filters accept (V044 CHECK constraints).</summary>
public static class EntityVocabulary
{
    public static readonly IReadOnlySet<string> Types = new HashSet<string>(StringComparer.Ordinal)
        { "equipment", "team", "location", "system", "person", "party", "product" };

    public static readonly IReadOnlySet<string> EntityStatuses = new HashSet<string>(StringComparer.Ordinal)
        { "active", "merged" };

    public static readonly IReadOnlySet<string> ProposalStatuses = new HashSet<string>(StringComparer.Ordinal)
        { "pending", "approved", "rejected", "superseded" };

    public const string DefaultEntityStatus = "active";
    public const string DefaultProposalStatus = "pending";
}

/// <summary>Page-size bounds shared by both lists. A value outside them is refused, never clamped.</summary>
public static class EntityPaging
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    /// <summary>Entity detail returns at most this many aliases and reports truncation.</summary>
    public const int MaxDetailAliases = 200;
    public const int MaxSearchLength = 100;
}

// ── Queries ──────────────────────────────────────────────────────────────────────────────────────────────

/// <param name="Type">An approved entity type, or null for every type.</param>
/// <param name="Status"><c>active</c> or <c>merged</c>.</param>
/// <param name="SearchKey">The company-name-normalized search text, matched as a substring of <c>name_key</c>; or null.</param>
public sealed record EntityListQuery(string? Type, string Status, string? SearchKey, int Limit, EntityRegistryCursor? After);

public sealed record ProposalListQuery(string Status, int Limit, EntityRegistryCursor? After);

// ── Read models (already minimized: no digest, no fingerprint, no attribution) ─────────────────────────────

public sealed record EntitySummary(
    string Id, string Name, string Type, string Status, long AliasCount, IReadOnlyList<string> SourceSystems);

public sealed record EntityListItem(
    string Id, string Name, string Type, string Status, long AliasCount, IReadOnlyList<string> SourceSystems,
    DateTimeOffset CreatedAt);

public sealed record EntityAlias(
    Guid ConnectorId, string SourceSystem, string SourceModel, string SourceId, string LinkMethod,
    double ConfidenceScore, DateTimeOffset CreatedAt);

public sealed record EntityDetail(
    string Id, string Name, string Type, string Status, string? MergedIntoId, DateTimeOffset? MergedAt,
    DateTimeOffset CreatedAt, IReadOnlyList<EntityAlias> Aliases, long AliasCount, bool AliasesTruncated,
    long PendingProposalCount);

public sealed record MergeProposal(
    Guid Id, string Status, string Origin, double ConfidenceScore, string EvidenceType, DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt, Guid? ReviewedBy, DateTimeOffset? SupersededAt, string? SupersededReason, bool Stale,
    EntitySummary Source, EntitySummary Target);

public sealed record EntityPage(IReadOnlyList<EntityListItem> Items, EntityRegistryCursor? Next);

public sealed record ProposalPage(IReadOnlyList<MergeProposal> Items, EntityRegistryCursor? Next);

// ── Decisions ────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>Who decided, from the validated token only (<c>sub</c>), and which request it was.</summary>
public readonly record struct EntityReviewActor(Guid UserId, string RequestId);

public enum ProposalDecisionStatus
{
    /// <summary>No tenant-visible proposal with that id (unknown and foreign are the same answer).</summary>
    NotFound,

    /// <summary>
    /// Not pending, or its entities are no longer mergeable (retired, type-mismatched), or a concurrent decision won
    /// (including a deadlock / serialization failure). Nothing was changed.
    /// </summary>
    Conflict,

    Approved,
    Rejected,
}

public sealed record ProposalDecision(
    ProposalDecisionStatus Status, Guid ProposalId, string? SurvivorEntityId = null, string? RetiredEntityId = null);

public interface IEntityRegistryRepository
{
    Task<EntityPage> ListEntitiesAsync(Guid organizationId, EntityListQuery query, CancellationToken ct);

    Task<EntityDetail?> GetEntityAsync(Guid organizationId, string entityId, CancellationToken ct);

    Task<ProposalPage> ListProposalsAsync(Guid organizationId, ProposalListQuery query, CancellationToken ct);

    Task<ProposalDecision> ApproveAsync(Guid organizationId, Guid proposalId, EntityReviewActor actor, CancellationToken ct);

    Task<ProposalDecision> RejectAsync(Guid organizationId, Guid proposalId, EntityReviewActor actor, CancellationToken ct);
}

/// <summary>
/// A database invariant this surface relies on did not hold (an expected single-row write touched another count).
/// Deliberately NOT an <see cref="InvalidOperationException"/>: the global filter maps those to 409 with their message,
/// and this is a server fault — 500 with the fixed generic message, after the transaction rolled back.
/// </summary>
public sealed class EntityRegistryIntegrityException(string message) : Exception(message);
