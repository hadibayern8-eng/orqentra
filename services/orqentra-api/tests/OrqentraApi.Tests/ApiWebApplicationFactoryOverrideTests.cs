using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests;

/// <summary>
/// THE SHARED HARNESS RULE, PINNED: which test override actually reaches the host.
///
/// <see cref="ApiWebApplicationFactory"/> swaps a set of production services for in-memory doubles in
/// its own <c>CreateHost</c>. That swap runs AFTER any <c>WithWebHostBuilder(...)</c> callback, so a test
/// that "replaces" one of those same services that way is silently overruled — its double is never
/// installed, and an assertion such as "the secret store was never called" passes for the wrong
/// reason. This was found in C+1, where it had made two pre-existing tests vacuous.
///
/// The fix is <see cref="ApiWebApplicationFactory.TestOverrides"/>, which runs LAST. These tests pin
/// both halves of the rule by resolving marker instances from the ACTUAL host — never by inferring
/// installation from a response status — so any later reordering of the factory fails here first.
/// </summary>
public sealed class ApiWebApplicationFactoryOverrideTests
{
    // ── TestOverrides is the last writer ──────────────────────────────────────

    [Fact]
    public void TestOverrides_WinsOverTheFactorysOwnSingletonSwap()
    {
        var marker = Marker<ISecretStore>();
        using var factory = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<ISecretStore>();
                services.AddSingleton(marker);
            },
        };

        factory.Services.GetRequiredService<ISecretStore>().Should().BeSameAs(marker,
            "TestOverrides must run after the factory's own ISecretStore swap");
    }

    [Fact]
    public void TestOverrides_WinsOverTheFactorysOwnScopedSwap()
    {
        var marker = Marker<IOdooConnectorService>();
        using var factory = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<IOdooConnectorService>();
                services.AddSingleton(marker);
            },
        };

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IOdooConnectorService>().Should().BeSameAs(marker,
            "TestOverrides must run after the factory's own scoped IOdooConnectorService swap");
    }

    /// <summary>
    /// Structural half of "last": nothing may be registered after the hook in the factory's swap
    /// callback. A swap added below it would silently beat every TestOverrides for that type.
    /// </summary>
    [Fact]
    public void TestOverrides_IsTheFinalStatementOfTheFactorysSwapCallback()
    {
        var source = File.ReadAllText(Path.Combine(ProjectRoot(), "tests/OrqentraApi.Tests/ApiWebApplicationFactory.cs"));

        const string hook = "TestOverrides?.Invoke(services);";
        var at = source.IndexOf(hook, StringComparison.Ordinal);
        at.Should().BeGreaterThan(0, "the factory must invoke TestOverrides");

        var end = source.IndexOf("return base.CreateHost(builder);", at, StringComparison.Ordinal);
        end.Should().BeGreaterThan(at, "the hook must sit inside CreateHost, before the host is built");

        var after = System.Text.RegularExpressions.Regex.Replace(
            source[(at + hook.Length)..end], @"//.*?$", "", System.Text.RegularExpressions.RegexOptions.Multiline);
        after.Should().NotContain("services.", "no registration may follow the TestOverrides hook");
    }

    // ── Lifetime and isolation ────────────────────────────────────────────────

    [Fact]
    public void TestOverrides_RunsExactlyOncePerConstructedHost()
    {
        var calls = 0;
        using var factory = new ApiWebApplicationFactory { TestOverrides = _ => calls++ };

        _ = factory.Services;
        _ = factory.Services;
        using (factory.CreateClient()) { }
        calls.Should().Be(1, "one factory builds one host, and the hook runs while building it");

        // A WithWebHostBuilder child is a SECOND host built through the same CreateHost — so the
        // hook runs once more, for that host, and the child inherits the override.
        using var child = factory.WithWebHostBuilder(_ => { });
        _ = child.Services;
        calls.Should().Be(2);
    }

    [Fact]
    public void TestOverrides_DefaultsToNull_AndNeverLeaksIntoAnotherFactory()
    {
        var marker = Marker<ISecretStore>();
        using var overridden = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<ISecretStore>();
                services.AddSingleton(marker);
            },
        };
        overridden.Services.GetRequiredService<ISecretStore>().Should().BeSameAs(marker);

        using var plain = new ApiWebApplicationFactory();
        plain.TestOverrides.Should().BeNull("a factory nobody configured must behave exactly as before");
        plain.Services.GetRequiredService<ISecretStore>().Should().BeOfType<InMemorySecretStore>(
            "an override is instance state of one factory, never shared or static");
    }

    // ── The WithWebHostBuilder rule, characterised ────────────────────────────

    /// <summary>
    /// THE HAZARD ITSELF, characterised so it cannot be forgotten: a WithWebHostBuilder replacement
    /// of a service the factory also swaps is DISCARDED. If a framework or factory change ever
    /// makes this assertion fail, the rule has changed and every classification that relied on it —
    /// see the TestOverrides doc on the factory — must be re-reviewed.
    /// </summary>
    [Fact]
    public void WithWebHostBuilder_CannotReplaceAServiceTheFactoryItselfSwaps()
    {
        var marker = Marker<ISecretStore>();
        using var root = new ApiWebApplicationFactory();
        using var derived = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISecretStore>();
            services.AddSingleton(marker);
        }));

        var resolved = derived.Services.GetRequiredService<ISecretStore>();
        resolved.Should().NotBeSameAs(marker,
            "the factory's own ISecretStore swap runs after ConfigureTestServices and wins");
        resolved.Should().BeOfType<InMemorySecretStore>();
    }

    /// <summary>
    /// And the SAFE case, which several suites rely on: WithWebHostBuilder DOES replace a production
    /// registration the factory leaves alone. This is what keeps those suites' overrides effective.
    /// </summary>
    [Fact]
    public void WithWebHostBuilder_DoesReplaceAServiceTheFactoryLeavesAlone()
    {
        var marker = Marker<IConnectorConfigurationRepository>();
        using var root = new ApiWebApplicationFactory();
        using var derived = root.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IConnectorConfigurationRepository>();
            services.AddSingleton(marker);
        }));

        using var scope = derived.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IConnectorConfigurationRepository>().Should().BeSameAs(marker);
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>A distinctive instance of <typeparamref name="T"/> that throws if anything calls it.</summary>
    private static T Marker<T>() where T : class => DispatchProxy.Create<T, InertMarkerProxy>();

    /// <summary>Resolved and compared by reference only; any member call means a test leaked into it.</summary>
    public class InertMarkerProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new InvalidOperationException(
                $"{targetMethod?.DeclaringType?.Name}.{targetMethod?.Name}: an override marker is " +
                "resolved and compared, never called.");
    }

    private static string ProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable");
        return dir!.FullName;
    }
}
