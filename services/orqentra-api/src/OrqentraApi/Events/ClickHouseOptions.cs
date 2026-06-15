namespace OrqentraApi.Events;

public sealed class ClickHouseOptions
{
    public string Url { get; set; } = "http://localhost:8123";
    public string Username { get; set; } = "default";
    public string Password { get; set; } = "";
    public string Database { get; set; } = "orqentra";
    public string EventsTable { get; set; } = "events";
}
