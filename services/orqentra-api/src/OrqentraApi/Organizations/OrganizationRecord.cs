namespace OrqentraApi.Organizations;

public sealed record OrganizationRecord(
    Guid   Id,
    string Name,
    string Slug,
    string Timezone,
    string Region);
