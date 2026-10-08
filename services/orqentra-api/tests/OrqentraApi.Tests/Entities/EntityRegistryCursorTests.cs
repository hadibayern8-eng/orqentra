using System.Text;
using FluentAssertions;
using OrqentraApi.Entities;

namespace OrqentraApi.Tests.Entities;

/// <summary>The opaque entity-registry cursor: round trip, and every malformed or foreign input refused.</summary>
public sealed class EntityRegistryCursorTests
{
    private static readonly string EntityId = "ent_" + new Guid("11111111-2222-4333-8444-555555555555");
    private const string ProposalId = "99999999-8888-4777-8666-555555555555";

    public static string Raw(string json)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public void RoundTrips_ExactInstantAndId_ForBothKinds()
    {
        var at = new DateTimeOffset(2026, 10, 8, 12, 34, 56, TimeSpan.FromHours(3)).AddTicks(1230);
        var entity = EntityRegistryCursorCodec.Decode(
            EntityRegistryCursorCodec.Encode(new(EntityCursorKind.Entity, at, EntityId)), EntityCursorKind.Entity);
        entity.CreatedAt.Should().Be(at);
        entity.Id.Should().Be(EntityId);
        var proposal = EntityRegistryCursorCodec.Decode(
            EntityRegistryCursorCodec.Encode(new(EntityCursorKind.Proposal, at, ProposalId)), EntityCursorKind.Proposal);
        proposal.Id.Should().Be(ProposalId);
    }

    [Fact]
    public void TheWireForm_IsOpaqueUrlSafe_AndCarriesNoTenant()
    {
        var wire = EntityRegistryCursorCodec.Encode(new(EntityCursorKind.Entity, DateTimeOffset.UtcNow, EntityId));
        wire.Should().MatchRegex("^[A-Za-z0-9_-]+$");
        Encoding.UTF8.GetString(Convert.FromBase64String(wire.Replace('-', '+').Replace('_', '/') + new string('=', (4 - wire.Length % 4) % 4)))
            .Should().NotContain("org");
    }

    public static IEnumerable<object[]> Invalid()
    {
        var ok = $"\"c\":\"2026-10-08T00:00:00.0000000+00:00\",\"i\":\"{EntityId}\"";
        yield return [""];
        yield return ["@@@"];
        yield return ["a"];
        yield return [Raw("not json")];
        yield return [Raw("{}")];
        yield return [Raw($"{{\"v\":2,\"k\":\"entity\",{ok}}}")];
        yield return [Raw($"{{\"v\":1,\"k\":\"proposal\",{ok}}}")];
        yield return [Raw($"{{\"v\":1,{ok}}}")];
        yield return [Raw($"{{\"v\":1,\"k\":\"entity\",{ok},\"o\":\"00000000-0000-0000-0000-000000000002\"}}")];
        yield return [Raw($"{{\"v\":1,\"k\":\"entity\",\"c\":\"yesterday\",\"i\":\"{EntityId}\"}}")];
        yield return [Raw("{\"v\":1,\"k\":\"entity\",\"c\":\"2026-10-08T00:00:00.0000000+00:00\",\"i\":\"ent_proposed_x\"}")];
        yield return [Raw($"{{\"v\":1,\"k\":\"entity\",\"c\":\"2026-10-08T00:00:00.0000000+00:00\",\"i\":\"{EntityId.ToUpperInvariant()}\"}}")];
        yield return [Raw($"{{\"v\":1,\"k\":\"entity\",{ok}}}") + "=="];
        yield return [new string('A', 600)];
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void EveryMalformedForeignOrTamperedCursor_IsRefused(string cursor)
    {
        var act = () => EntityRegistryCursorCodec.Decode(cursor, EntityCursorKind.Entity);
        act.Should().Throw<EntityRegistryCursorException>();
    }

    [Fact]
    public void AProposalCursor_RequiresACanonicalLowercaseUuid()
    {
        var act = () => EntityRegistryCursorCodec.Decode(
            Raw("{\"v\":1,\"k\":\"proposal\",\"c\":\"2026-10-08T00:00:00.0000000+00:00\",\"i\":\"99999999-8888-4777-8666-55555555555A\"}"),
            EntityCursorKind.Proposal);
        act.Should().Throw<EntityRegistryCursorException>();
    }
}
