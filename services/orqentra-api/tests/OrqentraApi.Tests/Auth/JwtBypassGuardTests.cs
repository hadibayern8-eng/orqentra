using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace OrqentraApi.Tests.Auth;

// Run these tests sequentially (not in parallel) because they mutate ASPNETCORE_ENVIRONMENT.
[Collection("EnvironmentSensitive")]
public sealed class JwtBypassGuardTests
{
    [Fact]
    public void App_ThrowsAtStartup_WhenBypassEnabledInProduction()
    {
        var saved = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Production");
        try
        {
            WebApplicationFactory<Program>? factory = null;
            try
            {
                factory = new WebApplicationFactory<Program>()
                    .WithWebHostBuilder(host =>
                        host.UseSetting("Auth:BypassSignatureValidation", "true"));

                // CreateClient triggers host construction and startup (EnsureServer).
                var act = () => { _ = factory.CreateClient(); };
                act.Should().Throw<Exception>()
                    .WithMessage("*bypass*",
                        because: "bypass must be rejected when Production environment is active");
            }
            finally
            {
                factory?.Dispose();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", saved);
        }
    }

    [Fact]
    public void App_StartsSuccessfully_WhenBypassEnabledInDevelopment()
    {
        // Development is the default test environment; no env var change needed.
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(host =>
            {
                host.UseEnvironment("Development");
                host.UseSetting("Auth:BypassSignatureValidation", "true");
            });

        var act = () => { _ = factory.CreateClient(); };
        act.Should().NotThrow("bypass is permitted in Development");
    }
}
