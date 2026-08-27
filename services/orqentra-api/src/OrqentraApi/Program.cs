using OrqentraApi;
using OrqentraApi.Middleware;

var builder = WebApplication.CreateBuilder(args);

// ── Services ──────────────────────────────────────────────────────────────────
// EVERY registration lives in OrqentraApiServiceRegistration, and this is the only line that
// applies them. That single definition is what lets the production-composition test validate THIS
// graph rather than a test-authored imitation of it — see the type's own comment for the D3C-C
// captive-dependency defect that motivated it.
builder.Services.AddOrqentraApiServices(builder.Configuration);

// ─────────────────────────────────────────────────────────────────────────────
var app = builder.Build();

// ── Middleware pipeline (order matters) ───────────────────────────────────────
app.UseMiddleware<RequestIdMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Orqentra API v1"));
}

if (app.Environment.IsDevelopment())
    app.UseCors("LocalDashboard");

app.UseAuthentication();
app.UseMiddleware<OrganizationContextMiddleware>(); // must run after UseAuthentication
app.UseAuthorization();

app.MapControllers();

app.Run();

// Expose Program for WebApplicationFactory in tests
public partial class Program { }
