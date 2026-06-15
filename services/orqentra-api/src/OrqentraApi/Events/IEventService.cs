using OrqentraApi.Events.Dto;

namespace OrqentraApi.Events;

public interface IEventService
{
    Task<IReadOnlyList<EventResponse>> ListRecentAsync(string organizationId, int limit, string? search = null, CancellationToken ct = default);
    Task<EventResponse?> GetByIdAsync(string eventId, string organizationId, CancellationToken ct = default);
}
