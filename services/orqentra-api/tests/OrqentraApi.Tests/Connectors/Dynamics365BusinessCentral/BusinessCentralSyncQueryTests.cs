using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S5 — the outgoing sync query, and the continuation policy.
///
/// The query is pinned field by field because every option here is a security or correctness decision:
/// the window bounds the extraction, the order is what the cursor algorithm depends on, and the select
/// list is the whole data-minimization control. The continuation policy is pinned by a hostile matrix,
/// because a continuation link is the one vendor-supplied string this connector could dereference.
/// </summary>
public sealed class BusinessCentralSyncQueryTests
{
    private static readonly DateTimeOffset Lower = new(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Cutoff = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private static string Collection(BusinessCentralSyncStream stream)
        => BusinessCentralSyncQueryPolicy.CollectionPath(EnvironmentName, CompanyId, stream);

    private static string Initial(BusinessCentralSyncStream stream)
        => BusinessCentralSyncQueryPolicy.InitialPath(EnvironmentName, CompanyId, stream, Lower, Cutoff);

    // ── The initial request ───────────────────────────────────────────────────

    [Theory]
    [InlineData(BusinessCentralSyncStream.SalesOrders, "salesOrders")]
    [InlineData(BusinessCentralSyncStream.ItemLedgerEntries, "itemLedgerEntries")]
    public void TheInitialRequest_IsTheCompanyScopedCollection_WithTheBoundedWindowAndFixedOrder(
        BusinessCentralSyncStream stream, string resource)
    {
        var path = Initial(stream);
        var uri = new Uri("https://api.businesscentral.dynamics.com" + path);
        var query = QueryHelpers.ParseQuery(uri.Query);

        uri.AbsolutePath.Should().Be($"/v2.0/{EnvironmentName}/api/v2.0/companies({CompanyId:D})/{resource}");

        query["$filter"].ToString().Should().Be(
            "lastModifiedDateTime ge 2026-02-01T00:00:00.000Z and lastModifiedDateTime le 2026-03-01T10:00:00.000Z");
        query["$orderby"].ToString().Should().Be("lastModifiedDateTime asc");
        query.Should().ContainKey("$select");

        query.Keys.Should().BeEquivalentTo(["$filter", "$orderby", "$select"],
            "client paging is never requested: $skip and $top are absent by construction");
    }

    [Fact]
    public void TheSalesOrderProjection_IsExactlyTheApprovedAllowlist_AndExcludesEveryPiiField()
    {
        var fields = BusinessCentralSyncQueryPolicy.SalesOrderSelect.Split(',');

        fields.Should().BeEquivalentTo(
        [
            "id", "number", "orderDate", "postingDate", "requestedDeliveryDate", "customerId",
            "customerNumber", "currencyCode", "totalAmountExcludingTax", "totalTaxAmount",
            "totalAmountIncludingTax", "fullyShipped", "status", "lastModifiedDateTime",
        ]);

        foreach (var excluded in new[]
                 {
                     "customerName", "billToName", "shipToName", "shipToContact", "sellToAddressLine1",
                     "billToAddressLine1", "shipToAddressLine1", "sellToCity", "phoneNumber", "email",
                     "salesperson", "externalDocumentNumber",
                 })
        {
            BusinessCentralSyncQueryPolicy.SalesOrderSelect.Should().NotContain(excluded);
        }
    }

    [Fact]
    public void TheItemLedgerProjection_IsExactlyTheApprovedAllowlist_AndExcludesFreeText()
    {
        var fields = BusinessCentralSyncQueryPolicy.ItemLedgerEntrySelect.Split(',');

        fields.Should().BeEquivalentTo(
        [
            "id", "entryNumber", "itemNumber", "postingDate", "entryType", "documentNumber",
            "documentType", "sourceType", "sourceNumber", "quantity", "costAmountActual",
            "salesAmountActual", "lastModifiedDateTime",
        ]);

        BusinessCentralSyncQueryPolicy.ItemLedgerEntrySelect.Should().NotContain("description");
    }

    [Fact]
    public void TheWindowFilter_UsesOneFieldAndAnd_NeverOrAcrossTwoFields()
    {
        var filter = BusinessCentralSyncQueryPolicy.FilterFor(Lower, Cutoff);

        filter.Should().NotContain(" or ",
            "Business Central documents that OR cannot apply filters to two different fields, which is " +
            "exactly why this design resumes inclusively instead of using a tuple cursor");
        filter.Split("lastModifiedDateTime").Should().HaveCount(3, "both bounds are on the same field");
    }

    // ── Continuation: what is accepted ────────────────────────────────────────

    [Fact]
    public void AnAbsoluteContinuationOnThePinnedCollection_IsAccepted_AndItsOpaqueTokenIsPreserved()
    {
        var collection = Collection(BusinessCentralSyncStream.SalesOrders);
        var link = $"https://api.businesscentral.dynamics.com{collection}?$skiptoken=abc%3D%3D";

        var accepted = BusinessCentralSyncQueryPolicy.TryAcceptContinuation(
            link, collection, BusinessCentralSyncQueryPolicy.FilterFor(Lower, Cutoff),
            BusinessCentralSyncQueryPolicy.SalesOrderSelect, out var next);

        accepted.Should().BeTrue();
        next.Should().Contain("$skiptoken=abc%3D%3D", "the token is opaque and is never decoded or rewritten");
    }

    [Fact]
    public void ARelativeContinuationBeneathThePinnedOrigin_IsAccepted()
    {
        var collection = Collection(BusinessCentralSyncStream.SalesOrders);

        var accepted = BusinessCentralSyncQueryPolicy.TryAcceptContinuation(
            $"{collection}?$skiptoken=t2", collection,
            BusinessCentralSyncQueryPolicy.FilterFor(Lower, Cutoff),
            BusinessCentralSyncQueryPolicy.SalesOrderSelect, out var next);

        accepted.Should().BeTrue();
        next.Should().StartWith(collection);
    }

    [Fact]
    public void AContinuationRepeatingTheOriginalOptionsUnchanged_IsAccepted()
    {
        var collection = Collection(BusinessCentralSyncStream.SalesOrders);
        var filter = BusinessCentralSyncQueryPolicy.FilterFor(Lower, Cutoff);
        var select = BusinessCentralSyncQueryPolicy.SalesOrderSelect;

        var link = QueryHelpers.AddQueryString(
            "https://api.businesscentral.dynamics.com" + collection,
            new Dictionary<string, string?>
            {
                ["$filter"] = filter,
                ["$orderby"] = "lastModifiedDateTime asc",
                ["$select"] = select,
                ["$skiptoken"] = "t3",
            });

        BusinessCentralSyncQueryPolicy.TryAcceptContinuation(link, collection, filter, select, out _)
            .Should().BeTrue("percent-encoding differences are compared on decoded values, not raw text");
    }

    // ── Continuation: the hostile matrix, all fail closed ─────────────────────

    public static TheoryData<string, string> RefusedLinks()
    {
        var collection = BusinessCentralSyncQueryPolicy.CollectionPath(
            EnvironmentName, CompanyId, BusinessCentralSyncStream.SalesOrders);
        const string host = "https://api.businesscentral.dynamics.com";

        return new TheoryData<string, string>
        {
            { $"https://evil.example.com{collection}?$skiptoken=t", "a foreign host" },
            { $"https://api.businesscentral.dynamics.com.evil.example.com{collection}", "a lookalike host" },
            { $"https://93.184.216.34{collection}", "an IP literal" },
            { $"http://api.businesscentral.dynamics.com{collection}", "plain http" },
            { $"https://api.businesscentral.dynamics.com:8443{collection}", "a non-default port" },
            { $"https://user:pass@api.businesscentral.dynamics.com{collection}", "userinfo" },
            { $"//api.businesscentral.dynamics.com{collection}", "a scheme-relative authority" },
            { $"{host}/v2.0/other/api/v2.0/companies({CompanyId:D})/salesOrders", "another environment" },
            { $"{host}/v2.0/{EnvironmentName}/api/v2.0/companies(00000000-0000-4000-8000-000000000999)/salesOrders",
                "another company" },
            { $"{host}/v2.0/{EnvironmentName}/api/v2.0/companies({CompanyId:D})/itemLedgerEntries",
                "another entity" },
            { $"{host}{collection}/../itemLedgerEntries", "a traversal segment" },
            { $"{host}{collection}(00000000-0000-4000-8000-000000000001)", "a deeper resource" },
            { $"{host}{collection}/lines", "a suffix path" },
            { $"{host}{collection}?$skiptoken=t&$top=5", "an unexpected $top" },
            { $"{host}{collection}?$skiptoken=t&$skip=5", "an unexpected $skip" },
            { $"{host}{collection}?$skiptoken=t&$expand=lines", "an unexpected $expand" },
            { $"{host}{collection}?$skiptoken=t&$count=true", "an unexpected $count" },
            { $"{host}{collection}?$skiptoken=t&custom=1", "an unknown query key" },
            { $"{host}{collection}?$skiptoken=t&$skiptoken=u", "a duplicated query key" },
            { $"{host}{collection}?$select=id,customerName", "a mutated $select" },
            { $"{host}{collection}?$filter=lastModifiedDateTime ge 1900-01-01T00:00:00.000Z", "a mutated $filter" },
            { $"{host}{collection}?$orderby=lastModifiedDateTime desc", "a mutated $orderby" },
            { "not a uri at all", "a malformed link" },
            { "", "an empty link" },
        };
    }

    [Theory]
    [MemberData(nameof(RefusedLinks))]
    public void AnUnsafeContinuation_IsRefused(string link, string because)
    {
        var collection = Collection(BusinessCentralSyncStream.SalesOrders);

        var accepted = BusinessCentralSyncQueryPolicy.TryAcceptContinuation(
            link, collection, BusinessCentralSyncQueryPolicy.FilterFor(Lower, Cutoff),
            BusinessCentralSyncQueryPolicy.SalesOrderSelect, out var next);

        accepted.Should().BeFalse($"the policy fails closed on {because}");
        next.Should().BeEmpty();
    }

    [Fact]
    public void TheAcceptedContinuationPath_StaysBeneathTheEnvironmentPrefix_SoTheOutboundGuardStillApplies()
    {
        var collection = Collection(BusinessCentralSyncStream.ItemLedgerEntries);

        BusinessCentralSyncQueryPolicy.TryAcceptContinuation(
            $"https://api.businesscentral.dynamics.com{collection}?$skiptoken=t", collection,
            BusinessCentralSyncQueryPolicy.FilterFor(Lower, Cutoff),
            BusinessCentralSyncQueryPolicy.ItemLedgerEntrySelect, out var next).Should().BeTrue();

        next.Should().StartWith(BusinessCentralEndpointPolicy.ApiPrefix(EnvironmentName));
    }
}
