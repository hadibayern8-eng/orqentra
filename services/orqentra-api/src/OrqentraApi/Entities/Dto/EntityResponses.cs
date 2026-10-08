using System.Text.Json.Serialization;

namespace OrqentraApi.Entities.Dto;

// The PUBLIC entity-registry wire contract (docs/05_API_SPEC.md → "Step 13"). Explicit DTOs, mapped field by field from
// the minimized read models: no repository model is ever serialized directly, and none of these types has a member for
// the evidence fingerprint, the alias evidence digest, the attributed alias, the founding canonical or an alias row id.

public sealed record EntityListItemResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("alias_count")] long AliasCount,
    [property: JsonPropertyName("source_systems")] IReadOnlyList<string> SourceSystems,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt)
{
    public static EntityListItemResponse From(EntityListItem e)
        => new(e.Id, e.Name, e.Type, e.Status, e.AliasCount, e.SourceSystems, e.CreatedAt);
}

public sealed record EntitySummaryResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("alias_count")] long AliasCount,
    [property: JsonPropertyName("source_systems")] IReadOnlyList<string> SourceSystems)
{
    public static EntitySummaryResponse From(EntitySummary e)
        => new(e.Id, e.Name, e.Type, e.Status, e.AliasCount, e.SourceSystems);
}

public sealed record EntityAliasResponse(
    [property: JsonPropertyName("connector_id")] Guid ConnectorId,
    [property: JsonPropertyName("source_system")] string SourceSystem,
    [property: JsonPropertyName("source_model")] string SourceModel,
    [property: JsonPropertyName("source_id")] string SourceId,
    [property: JsonPropertyName("link_method")] string LinkMethod,
    [property: JsonPropertyName("confidence_score")] double ConfidenceScore,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt)
{
    public static EntityAliasResponse From(EntityAlias a)
        => new(a.ConnectorId, a.SourceSystem, a.SourceModel, a.SourceId, a.LinkMethod, a.ConfidenceScore, a.CreatedAt);
}

public sealed record EntityDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("merged_into_id")] string? MergedIntoId,
    [property: JsonPropertyName("merged_at")] DateTimeOffset? MergedAt,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("aliases")] IReadOnlyList<EntityAliasResponse> Aliases,
    [property: JsonPropertyName("alias_count")] long AliasCount,
    [property: JsonPropertyName("aliases_truncated")] bool AliasesTruncated,
    [property: JsonPropertyName("pending_proposal_count")] long PendingProposalCount)
{
    public static EntityDetailResponse From(EntityDetail e)
        => new(e.Id, e.Name, e.Type, e.Status, e.MergedIntoId, e.MergedAt, e.CreatedAt,
            e.Aliases.Select(EntityAliasResponse.From).ToList(), e.AliasCount, e.AliasesTruncated, e.PendingProposalCount);
}

public sealed record MergeProposalResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("origin")] string Origin,
    [property: JsonPropertyName("confidence_score")] double ConfidenceScore,
    [property: JsonPropertyName("evidence_type")] string EvidenceType,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("reviewed_at")] DateTimeOffset? ReviewedAt,
    [property: JsonPropertyName("reviewed_by")] Guid? ReviewedBy,
    [property: JsonPropertyName("superseded_at")] DateTimeOffset? SupersededAt,
    [property: JsonPropertyName("superseded_reason")] string? SupersededReason,
    [property: JsonPropertyName("stale")] bool Stale,
    [property: JsonPropertyName("source")] EntitySummaryResponse Source,
    [property: JsonPropertyName("target")] EntitySummaryResponse Target)
{
    public static MergeProposalResponse From(MergeProposal p)
        => new(p.Id, p.Status, p.Origin, p.ConfidenceScore, p.EvidenceType, p.CreatedAt, p.ReviewedAt, p.ReviewedBy,
            p.SupersededAt, p.SupersededReason, p.Stale, EntitySummaryResponse.From(p.Source),
            EntitySummaryResponse.From(p.Target));
}

/// <summary>A page: the items and the opaque cursor of the next page (null on the last page).</summary>
public sealed record EntityRegistryPageResponse<T>(
    [property: JsonPropertyName("items")] IReadOnlyList<T> Items,
    [property: JsonPropertyName("next_cursor")] string? NextCursor);

public sealed record ProposalApprovedResponse(
    [property: JsonPropertyName("proposal_id")] Guid ProposalId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("survivor_entity_id")] string SurvivorEntityId,
    [property: JsonPropertyName("retired_entity_id")] string RetiredEntityId);

public sealed record ProposalRejectedResponse(
    [property: JsonPropertyName("proposal_id")] Guid ProposalId,
    [property: JsonPropertyName("status")] string Status);
