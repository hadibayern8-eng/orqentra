using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Entities;
using OrqentraApi.Entities.Dto;
using OrqentraApi.Organizations;

namespace OrqentraApi.Controllers;

/// <summary>
/// The entity registry read and merge-review API (Build Order Step 13, S13-6; docs/05_API_SPEC.md → "Step 13").
/// Exactly five routes; no PATCH, create, delete, manual alias, manual merge, graph or provisioning route exists.
///
///   GET  /v1/entities                               EntityRead
///   GET  /v1/entities/proposals                     EntityRead   (a literal segment: never an entity id)
///   GET  /v1/entities/{ent_&lt;uuid&gt;}                 EntityRead
///   POST /v1/entities/proposals/{uuid}/approve      EntityManage (bodiless)
///   POST /v1/entities/proposals/{uuid}/reject       EntityManage (bodiless)
///
/// AUTHORIZATION RUNS FIRST (the attributes), so a caller without the role gets 403 for every id, real or invented.
/// THE TENANT is the validated token's <c>org</c> claim only; THE REVIEWER is its <c>sub</c> claim only. Neither is ever
/// read from the route, query string or body.
///
/// UNKNOWN AND FOREIGN ARE ONE ANSWER: a well-formed id that is unknown, belongs to another tenant, or is not even a
/// possible id (including a historical <c>ent_proposed_*</c> placeholder) is the same fixed 404 — the last without a
/// database lookup.
/// </summary>
[ApiController]
[Route("v1/entities")]
[Authorize(Policy = EntityAuthorization.ReadPolicyName)]
public sealed class EntitiesController(IEntityRegistryRepository repository) : ControllerBase
{
    internal const string EntityNotFoundMessage = "Entity not found.";
    internal const string ProposalNotFoundMessage = "Entity merge proposal not found.";
    internal const string MergeConflictMessage =
        "The merge proposal is no longer pending or its entities can no longer be merged. Re-read it before deciding.";

    [HttpGet]
    public async Task<IActionResult> List()
    {
        if (!TryQuery(out var type, out var status, out var q, out var limit, out var cursor, out var repeated))
            return repeated!;
        if (type is not null && !EntityVocabulary.Types.Contains(type))
            return Invalid("VALIDATION_INVALID_ENUM", "type is not an approved entity type.", "type");
        if (status is not null && !EntityVocabulary.EntityStatuses.Contains(status))
            return Invalid("VALIDATION_INVALID_ENUM", "status must be 'active' or 'merged'.", "status");

        string? searchKey = null;
        if (q is not null)
        {
            if (q.Length < 1 || q.Length > EntityPaging.MaxSearchLength)
                return Invalid("VALIDATION_OUT_OF_RANGE", $"q must be 1 to {EntityPaging.MaxSearchLength} characters.", "q");
            searchKey = CompanyName.Normalize(q);
            if (searchKey.Length == 0)
                return Invalid("VALIDATION_INVALID_FORMAT", "q must contain a non-whitespace character.", "q");
        }

        if (!TryLimit(limit, out var take, out var limitError)) return limitError!;
        if (!TryCursor(cursor, EntityCursorKind.Entity, out var after, out var cursorError)) return cursorError!;

        var page = await repository.ListEntitiesAsync(OrganizationId(),
            new EntityListQuery(type, status ?? EntityVocabulary.DefaultEntityStatus, searchKey, take, after),
            HttpContext.RequestAborted);
        return Page(page.Items.Select(EntityListItemResponse.From).ToList(), page.Next, take);
    }

    [HttpGet("proposals")]
    public async Task<IActionResult> Proposals()
    {
        if (!TryQuery(out _, out var status, out _, out var limit, out var cursor, out var repeated))
            return repeated!;
        if (status is not null && !EntityVocabulary.ProposalStatuses.Contains(status))
            return Invalid("VALIDATION_INVALID_ENUM",
                "status must be 'pending', 'approved', 'rejected' or 'superseded'.", "status");
        if (!TryLimit(limit, out var take, out var limitError)) return limitError!;
        if (!TryCursor(cursor, EntityCursorKind.Proposal, out var after, out var cursorError)) return cursorError!;

        var page = await repository.ListProposalsAsync(OrganizationId(),
            new ProposalListQuery(status ?? EntityVocabulary.DefaultProposalStatus, take, after),
            HttpContext.RequestAborted);
        return Page(page.Items.Select(MergeProposalResponse.From).ToList(), page.Next, take);
    }

    [HttpGet("{entityId}")]
    public async Task<IActionResult> Detail(string entityId)
    {
        var organizationId = OrganizationId();
        if (!EntityIdentifiers.IsCanonicalEntityId(entityId)) return EntityNotFound();

        var entity = await repository.GetEntityAsync(organizationId, entityId, HttpContext.RequestAborted);
        return entity is null ? EntityNotFound() : Ok(ResponseHelper.Ok(EntityDetailResponse.From(entity), HttpContext));
    }

    [HttpPost("proposals/{proposalId}/approve")]
    [Authorize(Policy = EntityAuthorization.ManagePolicyName)]
    public async Task<IActionResult> Approve(string proposalId)
    {
        if (!TryDecisionInput(proposalId, out var organizationId, out var id, out var actor, out var refusal))
            return refusal!;

        var decision = await repository.ApproveAsync(organizationId, id, actor, HttpContext.RequestAborted);
        return decision.Status switch
        {
            ProposalDecisionStatus.Approved => Ok(ResponseHelper.Ok(new ProposalApprovedResponse(
                decision.ProposalId, "approved", decision.SurvivorEntityId!, decision.RetiredEntityId!), HttpContext)),
            ProposalDecisionStatus.Conflict => MergeConflict(),
            _ => ProposalNotFound(),
        };
    }

    [HttpPost("proposals/{proposalId}/reject")]
    [Authorize(Policy = EntityAuthorization.ManagePolicyName)]
    public async Task<IActionResult> Reject(string proposalId)
    {
        if (!TryDecisionInput(proposalId, out var organizationId, out var id, out var actor, out var refusal))
            return refusal!;

        var decision = await repository.RejectAsync(organizationId, id, actor, HttpContext.RequestAborted);
        return decision.Status switch
        {
            ProposalDecisionStatus.Rejected => Ok(ResponseHelper.Ok(
                new ProposalRejectedResponse(decision.ProposalId, "rejected"), HttpContext)),
            ProposalDecisionStatus.Conflict => MergeConflict(),
            _ => ProposalNotFound(),
        };
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The list parameters, read RAW. Model binding would turn an empty or whitespace-only value into null and so make
    /// <c>q=</c> silently mean "no filter"; a present parameter is validated exactly as sent. A repeated parameter is
    /// refused rather than joined. Unknown parameters (an <c>organization_id</c>, say) are ignored: nothing here reads them.
    /// </summary>
    private bool TryQuery(out string? type, out string? status, out string? q, out string? limit, out string? cursor,
        out IActionResult? error)
    {
        type = status = q = limit = cursor = null;
        error = null;
        foreach (var name in new[] { "type", "status", "q", "limit", "cursor" })
        {
            if (!Request.Query.TryGetValue(name, out var values)) continue;
            if (values.Count != 1)
            {
                error = Invalid("VALIDATION_INVALID_FORMAT", $"{name} may be given at most once.", name);
                return false;
            }
            var value = values[0] ?? string.Empty;
            switch (name)
            {
                case "type": type = value; break;
                case "status": status = value; break;
                case "q": q = value; break;
                case "limit": limit = value; break;
                default: cursor = value; break;
            }
        }
        return true;
    }

    /// <summary>
    /// The shared decision preamble, in order: tenant and reviewer from the token (401 when malformed); a request body
    /// is refused (400) — there is nothing a caller may choose, least of all the survivor or the reviewer; then the id
    /// (malformed → the same 404 as unknown, with no lookup).
    /// </summary>
    private bool TryDecisionInput(
        string proposalId, out Guid organizationId, out Guid id, out EntityReviewActor actor, out IActionResult? refusal)
    {
        organizationId = OrganizationId();
        actor = new EntityReviewActor(ReviewerUserId(),
            HttpContext.Items[RequestIdMiddlewareKeys.RequestId] as string ?? HttpContext.TraceIdentifier);
        id = Guid.Empty;
        refusal = null;

        if (HasBody())
        {
            refusal = Invalid("VALIDATION_INVALID_FORMAT", "This request takes no body.", "body");
            return false;
        }
        if (!EntityIdentifiers.TryParseProposalId(proposalId, out id))
        {
            refusal = ProposalNotFound();
            return false;
        }
        return true;
    }

    private bool HasBody()
        => Request.ContentLength is > 0
           || (Request.ContentLength is null && Request.Headers.TransferEncoding.Count > 0);

    private Guid OrganizationId()
        => Guid.TryParse(HttpContext.RequireOrganizationId(), out var org)
            ? org
            : throw new UnauthorizedAccessException("The access token does not carry a valid organization claim");

    private static readonly Regex CanonicalUuid = new(
        "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The reviewing human: the validated token's <c>sub</c>, which orqentra-iam mints as <c>users.id</c>. A token
    /// without a canonical UUID subject is malformed credentials (401) — never a fake or system reviewer.
    /// </summary>
    private Guid ReviewerUserId()
    {
        var sub = HttpContext.User.FindFirst("sub")?.Value;
        return sub is not null && CanonicalUuid.IsMatch(sub) && Guid.TryParse(sub, out var user)
            ? user
            : throw new UnauthorizedAccessException("The access token does not carry a valid subject");
    }

    private bool TryLimit(string? raw, out int take, out IActionResult? error)
    {
        error = null;
        take = EntityPaging.DefaultLimit;
        if (raw is null) return true;
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out take))
        {
            error = Invalid("VALIDATION_INVALID_FORMAT", "limit must be an integer.", "limit");
            return false;
        }
        if (take < 1 || take > EntityPaging.MaxLimit)
        {
            error = Invalid("VALIDATION_OUT_OF_RANGE", $"limit must be between 1 and {EntityPaging.MaxLimit}.", "limit");
            return false;
        }
        return true;
    }

    private bool TryCursor(string? raw, EntityCursorKind kind, out EntityRegistryCursor? after, out IActionResult? error)
    {
        after = null;
        error = null;
        if (raw is null) return true;
        try
        {
            after = EntityRegistryCursorCodec.Decode(raw, kind);
            return true;
        }
        catch (EntityRegistryCursorException)
        {
            // The existing invalid-cursor contract (ConnectorReadController): 422 VALIDATION_ERROR, fixed message.
            error = UnprocessableEntity(ResponseHelper.Error(HttpContext,
                new ApiError("VALIDATION_ERROR", "The pagination cursor is invalid or expired.", "cursor")));
            return false;
        }
    }

    private OkObjectResult Page<T>(IReadOnlyList<T> items, EntityRegistryCursor? next, int take)
    {
        var nextCursor = next is null ? null : EntityRegistryCursorCodec.Encode(next);
        return Ok(ResponseHelper.Paginated(new EntityRegistryPageResponse<T>(items, nextCursor), HttpContext,
            new ApiPagination(Total: null, Limit: take, Cursor: nextCursor, HasMore: nextCursor is not null)));
    }

    private BadRequestObjectResult Invalid(string code, string message, string field)
        => BadRequest(ResponseHelper.Error(HttpContext, new ApiError(code, message, field)));

    private NotFoundObjectResult EntityNotFound()
        => NotFound(ResponseHelper.Error(HttpContext, new ApiError("ENTITY_NOT_FOUND", EntityNotFoundMessage)));

    private NotFoundObjectResult ProposalNotFound()
        => NotFound(ResponseHelper.Error(HttpContext, new ApiError("ENTITY_PROPOSAL_NOT_FOUND", ProposalNotFoundMessage)));

    private ConflictObjectResult MergeConflict()
        => Conflict(ResponseHelper.Error(HttpContext, new ApiError("ENTITY_MERGE_CONFLICT", MergeConflictMessage)));
}
