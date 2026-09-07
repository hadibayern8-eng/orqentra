using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-B — the optional, source-system-keyed history and discovery-read provider resolvers.
///
/// These mirror <c>ConnectorFrameworkTests</c>'s resolver coverage for
/// <see cref="ConnectorAdapterResolver"/> exactly, because both new resolvers are architecturally
/// the same shape: SCOPED, ordinal-exact identity matching, no fallback, duplicate identities fail
/// at construction, and absence of a registration is a legitimate, non-throwing answer.
///
/// No concrete Odoo provider exists at C+1-B — these tests use small fake providers defined at the
/// bottom of this file, exactly the way the empty registry must behave in production today.
/// </summary>
public sealed class ConnectorReadProviderResolverTests
{
    // ── History provider resolver ─────────────────────────────────────────────────────────────

    [Fact]
    public void HistoryResolver_EmptyRegistry_NeverThrowsFromConstructionAndAnswersAbsence()
    {
        var resolver = new ConnectorHistoryProviderResolver([]);

        resolver.RegisteredIdentities.Should().BeEmpty();
        resolver.Supports("odoo").Should().BeFalse();
        resolver.TryResolve("odoo", out var provider).Should().BeFalse();
        provider.Should().BeNull();

        var act = () => resolver.Resolve("odoo");
        act.Should().Throw<ConnectorReadProviderNotFoundException>();
    }

    [Fact]
    public void HistoryResolver_ResolvesTheExactRegisteredIdentity()
    {
        var provider = new FakeHistoryProvider("odoo");
        var resolver = new ConnectorHistoryProviderResolver([provider]);

        resolver.Supports("odoo").Should().BeTrue();
        resolver.Resolve("odoo").Should().BeSameAs(provider);
        resolver.TryResolve("odoo", out var resolved).Should().BeTrue();
        resolved.Should().BeSameAs(provider);
    }

    [Theory]
    [InlineData("Odoo")]
    [InlineData("ODOO")]
    [InlineData("odoo ")]
    [InlineData(" odoo")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("sap")]
    public void HistoryResolver_FailsExplicitly_ForAnythingThatIsNotTheExactIdentity(string sourceSystem)
    {
        var resolver = new ConnectorHistoryProviderResolver([new FakeHistoryProvider("odoo")]);

        resolver.Supports(sourceSystem).Should().BeFalse();
        resolver.TryResolve(sourceSystem, out var provider).Should().BeFalse();
        provider.Should().BeNull();

        var act = () => resolver.Resolve(sourceSystem);
        act.Should().Throw<ConnectorReadProviderNotFoundException>();
    }

    [Fact]
    public void HistoryResolver_DuplicateIdentities_FailDeterministicallyAtConstruction()
    {
        var act = () => new ConnectorHistoryProviderResolver(
            [new FakeHistoryProvider("odoo"), new FakeHistoryProvider("odoo")]);

        act.Should().Throw<ConnectorReadProviderRegistrationException>()
            .WithMessage("*claim source system 'odoo'*");
    }

    [Fact]
    public void HistoryResolver_EmptyDeclaredIdentity_IsRejectedAtConstruction()
    {
        var act = () => new ConnectorHistoryProviderResolver([new FakeHistoryProvider("")]);

        act.Should().Throw<ConnectorReadProviderRegistrationException>()
            .WithMessage("*empty source system*");
    }

    [Fact]
    public void HistoryResolver_RegisteredIdentities_ReflectsExactRegistrationsOnly()
    {
        var resolver = new ConnectorHistoryProviderResolver(
            [new FakeHistoryProvider("odoo"), new FakeHistoryProvider("wincc")]);

        resolver.RegisteredIdentities.Should().BeEquivalentTo(["odoo", "wincc"]);
    }

    // ── Discovery-read provider resolver (same behavioural contract) ─────────────────────────────

    [Fact]
    public void DiscoveryResolver_EmptyRegistry_NeverThrowsFromConstructionAndAnswersAbsence()
    {
        var resolver = new ConnectorDiscoveryReadProviderResolver([]);

        resolver.RegisteredIdentities.Should().BeEmpty();
        resolver.Supports("odoo").Should().BeFalse();
        resolver.TryResolve("odoo", out var provider).Should().BeFalse();
        provider.Should().BeNull();

        var act = () => resolver.Resolve("odoo");
        act.Should().Throw<ConnectorReadProviderNotFoundException>();
    }

    [Fact]
    public void DiscoveryResolver_ResolvesTheExactRegisteredIdentity()
    {
        var provider = new FakeDiscoveryReadProvider("odoo");
        var resolver = new ConnectorDiscoveryReadProviderResolver([provider]);

        resolver.Supports("odoo").Should().BeTrue();
        resolver.Resolve("odoo").Should().BeSameAs(provider);
        resolver.TryResolve("odoo", out var resolved).Should().BeTrue();
        resolved.Should().BeSameAs(provider);
    }

    [Theory]
    [InlineData("Odoo")]
    [InlineData("ODOO")]
    [InlineData("odoo ")]
    [InlineData(" odoo")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("sap")]
    public void DiscoveryResolver_FailsExplicitly_ForAnythingThatIsNotTheExactIdentity(string sourceSystem)
    {
        var resolver = new ConnectorDiscoveryReadProviderResolver([new FakeDiscoveryReadProvider("odoo")]);

        resolver.Supports(sourceSystem).Should().BeFalse();
        resolver.TryResolve(sourceSystem, out var provider).Should().BeFalse();
        provider.Should().BeNull();

        var act = () => resolver.Resolve(sourceSystem);
        act.Should().Throw<ConnectorReadProviderNotFoundException>();
    }

    [Fact]
    public void DiscoveryResolver_DuplicateIdentities_FailDeterministicallyAtConstruction()
    {
        var act = () => new ConnectorDiscoveryReadProviderResolver(
            [new FakeDiscoveryReadProvider("odoo"), new FakeDiscoveryReadProvider("odoo")]);

        act.Should().Throw<ConnectorReadProviderRegistrationException>()
            .WithMessage("*claim source system 'odoo'*");
    }

    [Fact]
    public void DiscoveryResolver_EmptyDeclaredIdentity_IsRejectedAtConstruction()
    {
        var act = () => new ConnectorDiscoveryReadProviderResolver([new FakeDiscoveryReadProvider("")]);

        act.Should().Throw<ConnectorReadProviderRegistrationException>()
            .WithMessage("*empty source system*");
    }

    [Fact]
    public void DiscoveryResolver_RegisteredIdentities_ReflectsExactRegistrationsOnly()
    {
        var resolver = new ConnectorDiscoveryReadProviderResolver(
            [new FakeDiscoveryReadProvider("odoo"), new FakeDiscoveryReadProvider("wincc")]);

        resolver.RegisteredIdentities.Should().BeEquivalentTo(["odoo", "wincc"]);
    }

    [Fact]
    public void HistoryAndDiscoveryResolvers_AreIndependentRegistries()
    {
        // An adapter registering a history provider does not imply a discovery-read provider (or
        // vice versa) — the two optional surfaces must never be conflated.
        var historyResolver = new ConnectorHistoryProviderResolver([new FakeHistoryProvider("odoo")]);
        var discoveryResolver = new ConnectorDiscoveryReadProviderResolver([]);

        historyResolver.Supports("odoo").Should().BeTrue();
        discoveryResolver.Supports("odoo").Should().BeFalse();
    }

    // ── Fakes ──────────────────────────────────────────────────────────────────────────────────

    private sealed class FakeHistoryProvider(string sourceSystem) : IConnectorHistoryProvider
    {
        public string SourceSystem { get; } = sourceSystem;

        public Task<ConnectorHistoryPage> GetHistoryAsync(
            ConnectorExecutionContext context, ConnectorHistoryQuery query, CancellationToken ct = default)
            => Task.FromResult(new ConnectorHistoryPage { Items = [], HasMore = false });
    }

    private sealed class FakeDiscoveryReadProvider(string sourceSystem) : IConnectorDiscoveryReadProvider
    {
        public string SourceSystem { get; } = sourceSystem;

        public Task<ConnectorDiscoverySnapshot?> GetLatestSnapshotAsync(
            ConnectorExecutionContext context, CancellationToken ct = default)
            => Task.FromResult<ConnectorDiscoverySnapshot?>(null);
    }
}
