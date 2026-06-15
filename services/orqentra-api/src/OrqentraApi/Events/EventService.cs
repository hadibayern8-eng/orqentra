using OrqentraApi.Events.Dto;

namespace OrqentraApi.Events;

public sealed class EventService(IEventRepository repo) : IEventService
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public async Task<IReadOnlyList<EventResponse>> ListRecentAsync(
        string organizationId, int limit, string? search = null, CancellationToken ct = default)
    {
        var clamped = Math.Clamp(limit, 1, MaxLimit);
        var records = await repo.ListRecentAsync(organizationId, clamped, search, ct);
        return records.Select(EventResponse.From).ToList();
    }

    public async Task<EventResponse?> GetByIdAsync(
        string eventId, string organizationId, CancellationToken ct = default)
    {
        var record = await repo.GetByIdAsync(eventId, organizationId, ct);
        return record is null ? null : EventResponse.From(record);
    }
}
