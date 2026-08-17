using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using OrqentraApi.Auth;

namespace OrqentraApi.Tests.Auth;

/// <summary>
/// Pins the two independent locks that keep anonymous tenant access out of Production.
///
/// <para>
/// Lock 1 (Program.cs, pre-existing): the host refuses to start at all if
/// <c>Auth:BypassSignatureValidation</c> is true while the environment is Production.
/// </para>
///
/// <para>
/// Lock 2 (this batch): <see cref="LegacyAnonymousTenantAccess"/> additionally requires the
/// environment to be Development or Test. Even if the startup guard were somehow bypassed or
/// removed, a Production host still could not enable anonymous tenant access by flipping a
/// configuration value. The two locks fail closed independently — neither relies on the other.
/// </para>
/// </summary>
public sealed class ProductionBypassGuardTests
{
    private static IConfiguration Config(bool bypass) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:BypassSignatureValidation"] = bypass ? "true" : "false",
            })
            .Build();

    private sealed class FakeEnvironment(string environmentName) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "OrqentraApi";
        public string WebRootPath { get; set; } = string.Empty;
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("production")]   // environment names are case-insensitive in ASP.NET Core
    public void NonDevelopmentEnvironment_CannotEnableAnonymousTenantAccess(string environmentName)
    {
        var resolved = LegacyAnonymousTenantAccess.Resolve(
            new FakeEnvironment(environmentName), Config(bypass: true));

        resolved.IsEnabled.Should().BeFalse(
            $"{environmentName} must never reach anonymous tenant access, even with the bypass flag set");
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Test")]
    public void DevelopmentOrTest_RequiresTheBypassFlagToBeExplicitlyOn(string environmentName)
    {
        LegacyAnonymousTenantAccess
            .Resolve(new FakeEnvironment(environmentName), Config(bypass: false))
            .IsEnabled.Should().BeFalse("the transitional mode is opt-in, never a default");

        LegacyAnonymousTenantAccess
            .Resolve(new FakeEnvironment(environmentName), Config(bypass: true))
            .IsEnabled.Should().BeTrue("explicit development opt-in must keep the dashboard working");
    }

    [Fact]
    public void MissingBypassSetting_DefaultsToDisabled()
    {
        var empty = new ConfigurationBuilder().Build();

        LegacyAnonymousTenantAccess
            .Resolve(new FakeEnvironment("Development"), empty)
            .IsEnabled.Should().BeFalse("absent configuration must fail closed, not open");
    }
}
