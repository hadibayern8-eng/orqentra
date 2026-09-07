using OrqentraApi.Organizations;

namespace OrqentraApi.Tests.Organizations;

/// <summary>
/// In-memory organization repository for integration tests.
/// Pre-seeded with the development organization used throughout the test suite.
///
/// This double reproduces the PostgreSQL repository's OBSERVABLE CONTRACT — normalized-name
/// collision detection and the audit record — so controller-level tests exercise the real
/// response mapping. It does NOT reproduce the mechanism: the advisory lock, the transaction and
/// the audit_log insert are only meaningful against a real database and are proven there.
/// </summary>
public sealed class InMemoryOrganizationRepository : IOrganizationRepository
{
    public static readonly Guid DevOrgId =
        Guid.Parse("00000000-0000-0000-0000-000000000001");

    private static readonly OrganizationRecord DefaultDevOrg = new(
        Id:       DevOrgId,
        Name:     "Integration Test Org",
        Slug:     "org-integration-test-001",
        Timezone: "UTC",
        Region:   "eu-west");

    /// <summary>One recorded audit write. Field KEYS only, mirroring the real writer.</summary>
    public readonly record struct AuditEntry(
        Guid OrganizationId,
        string? ActorUserId,
        string RequestId,
        IReadOnlyList<string> ChangedFields,
        bool LoginKeyChanged);

    private readonly Dictionary<Guid, OrganizationRecord> _store = new()
    {
        [DevOrgId] = DefaultDevOrg,
    };

    private readonly List<AuditEntry> _audit = [];

    /// <summary>Audit records written by successful updates, in order.</summary>
    public IReadOnlyList<AuditEntry> AuditEntries => _audit;

    public void Seed(OrganizationRecord record) => _store[record.Id] = record;

    /// <summary>Restores DevOrg to its original seeded state and removes any extra orgs.</summary>
    public void Reset()
    {
        _store.Clear();
        _store[DevOrgId] = DefaultDevOrg;
        _audit.Clear();
    }

    public Task<OrganizationRecord?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(_store.TryGetValue(id, out var r) ? r : null);

    public Task<OrganizationRecord?> UpdateAsync(
        Guid id, string name, string timezone, OrganizationActor actor,
        CancellationToken ct = default)
    {
        if (!_store.TryGetValue(id, out var existing))
            return Task.FromResult<OrganizationRecord?>(null);

        var normalized = CompanyName.Normalize(name);

        // Any OTHER organization holding this normalized name is a conflict; the row's own id is
        // excluded so a case- or spacing-only restyle never collides with itself.
        foreach (var other in _store.Values)
        {
            if (other.Id == id) continue;
            if (CompanyName.Normalize(other.Name) == normalized)
                throw new OrganizationNameConflictException(name);
        }

        var changed = new List<string>(2);
        if (!string.Equals(existing.Name, name, StringComparison.Ordinal)) changed.Add("name");
        if (!string.Equals(existing.Timezone, timezone, StringComparison.Ordinal)) changed.Add("timezone");

        var updated = existing with { Name = name, Timezone = timezone };
        _store[id] = updated;

        _audit.Add(new AuditEntry(
            OrganizationId: id,
            ActorUserId:    actor.UserId,
            RequestId:      actor.RequestId,
            ChangedFields:  changed,
            LoginKeyChanged: CompanyName.Normalize(existing.Name) != normalized));

        return Task.FromResult<OrganizationRecord?>(updated);
    }
}
