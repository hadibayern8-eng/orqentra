using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D3D addendum — the HTTP-level not-found contract for the OPERATE and MANAGE classes.
///
/// WHAT THIS ADDS THAT THE OTHER SUITES DO NOT
///
/// The role matrix proves an INSUFFICIENT role is refused with 403 before the lookup, so the refusal
/// says nothing about the target. The real-PostgreSQL suite proves RLS blocks cross-tenant access at
/// the database. Neither proves the remaining question, which is the one an attacker actually asks:
///
///     given a caller who IS authorized, does the API distinguish another tenant's connector from
///     one that never existed?
///
/// It must not. A 404 that differs — in status, in code, in shape — between "someone else owns this"
/// and "no such thing" is an existence oracle for other tenants' connectors, and adding a role gate
/// in front of the lookup is exactly the kind of change that can introduce one.
///
/// EVERY CASE CARRIES A POSITIVE CONTROL. Without one, three matching 404s could equally mean the
/// route is broken, the policy denies everyone, or the fixture never seeded anything.
///
/// The host runs entirely in-process — in-memory connector repository, in-memory Odoo service — so
/// the Operate positive control proves route resolution and tenant scoping WITHOUT an uncontrolled
/// external operation, and the Manage positive control mutates nothing outside the fixture.
/// </summary>
public sealed class ConnectorPolicyNotFoundContractTests
{
    private const string OrgA = "0a000000-0000-4000-8000-00000000000a";
    private const string OrgB = "0b000000-0000-4000-8000-00000000000b";

    private const string Manager = "manager";   // satisfies ConnectorOperate, not ConnectorManage
    private const string Admin = "admin";       // satisfies every connector policy

    private static async Task<Guid> RegisterAsync(WebApplicationFactory<Program> factory, string org)
    {
        var client = factory.CreateClientForOrg(org, Admin);   // registration is ConnectorManage
        var response = await client.PostAsJsonAsync(
            "/v1/connectors", ConnectorTestData.ValidPollingRequest());

        response.StatusCode.Should().Be(HttpStatusCode.Created,
            $"the fixture needs a real connector inside {org}");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();
    }

    private static async Task<HttpResponseMessage> CallAsync(
        WebApplicationFactory<Program> factory, string org, string role,
        string method, string path)
    {
        var client = factory.CreateClientForOrg(org, role);
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT") request.Content = JsonContent.Create(new { });
        return await client.SendAsync(request);
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = doc.RootElement.GetProperty("errors");
        return errors.GetArrayLength() == 0 ? null : errors[0].GetProperty("code").GetString();
    }

    // ── A. OPERATE ────────────────────────────────────────────────────────────

    /// <summary>
    /// A manager of Org A holds ConnectorOperate everywhere. That authority must not follow them
    /// across the tenant boundary: Org B's connector and a connector that never existed must be the
    /// same answer.
    /// </summary>
    [Fact]
    public async Task OperateClass_CannotDistinguishAnotherTenantsConnectorFromAMissingOne()
    {
        using var factory = new ApiWebApplicationFactory();

        var ownConnector = await RegisterAsync(factory, OrgA);
        var foreignConnector = await RegisterAsync(factory, OrgB);
        var nonexistent = Guid.NewGuid();

        // POSITIVE CONTROL: the same role, same route, own tenant. Without this, the two 404s below
        // could just as easily mean the route is unreachable or the policy denies everyone.
        var own = await CallAsync(factory, OrgA, Manager,
            "POST", $"/v1/connectors/{ownConnector}/test-connection");

        own.StatusCode.Should().NotBe(HttpStatusCode.Forbidden,
            "manager satisfies ConnectorOperate");
        own.StatusCode.Should().NotBe(HttpStatusCode.NotFound,
            "the connector exists inside the caller's own tenant, so the route resolves it");

        var foreign = await CallAsync(factory, OrgA, Manager,
            "POST", $"/v1/connectors/{foreignConnector}/test-connection");
        var missing = await CallAsync(factory, OrgA, Manager,
            "POST", $"/v1/connectors/{nonexistent}/test-connection");

        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "an Operate-authorized caller must not reach another tenant's connector");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Identical externally observable semantics — not merely the same status code.
        (await ErrorCodeAsync(foreign)).Should().Be(await ErrorCodeAsync(missing));

        var foreignBody = await foreign.Content.ReadAsStringAsync();
        foreignBody.Should().NotContain("odoo",
            "a foreign connector's source system must not leak through the not-found body");
        foreignBody.Should().NotContain(OrgB);
    }

    // NOT COVERED HERE, AND DELIBERATELY SO: the legacy sole-instance Odoo routes.
    //
    // POST /v1/connectors/odoo/test-connection resolves its connector through
    // IOdooConnectorService.RequireSoleConnectorIdAsync. The REAL implementation is tenant-scoped
    // and throws KeyNotFoundException -> 404 when the organization owns no Odoo connector. The
    // in-memory double this host installs ignores organizationId entirely and returns a stub id, so
    // an HTTP test here would assert the DOUBLE's behaviour and would pass or fail for reasons that
    // say nothing about production.
    //
    // Adjusting the double to satisfy an assertion would be worse than omitting it: the test would
    // then prove only that the double was edited. The property is proven where it can be, against
    // the real service, by OdooInstanceAddressingTests -
    //   LegacyResolution_PreservesNotFound_WhenTheOrganizationHasNoOdooConnector
    //   OrganizationA_CannotAddressOrganizationBsConnector
    //   CrossTenantAndNonExistent_AreIndistinguishable
    // and at the database layer by ConnectorPolicyCrossTenantRlsTests under real RLS.

    // ── B. MANAGE ─────────────────────────────────────────────────────────────

    /// <summary>
    /// An admin of Org A holds ConnectorManage everywhere. Disable is used as the safe Manage action:
    /// it mutates only the in-memory fixture, and if the tenant boundary leaked it would mutate
    /// another tenant's connector — which is precisely the failure being excluded.
    /// </summary>
    [Fact]
    public async Task ManageClass_CannotDistinguishAnotherTenantsConnectorFromAMissingOne()
    {
        using var factory = new ApiWebApplicationFactory();

        var ownConnector = await RegisterAsync(factory, OrgA);
        var foreignConnector = await RegisterAsync(factory, OrgB);
        var nonexistent = Guid.NewGuid();

        // POSITIVE CONTROL.
        var own = await CallAsync(factory, OrgA, Admin,
            "POST", $"/v1/connectors/{ownConnector}/disable");

        own.StatusCode.Should().Be(HttpStatusCode.OK,
            "an admin must be able to manage a connector inside their own tenant");

        var foreign = await CallAsync(factory, OrgA, Admin,
            "POST", $"/v1/connectors/{foreignConnector}/disable");
        var missing = await CallAsync(factory, OrgA, Admin,
            "POST", $"/v1/connectors/{nonexistent}/disable");

        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "ConnectorManage authority stops at the tenant boundary");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await ErrorCodeAsync(foreign)).Should().Be(await ErrorCodeAsync(missing));
        (await foreign.Content.ReadAsStringAsync()).Should().NotContain(OrgB);

        // AND THE FOREIGN CONNECTOR IS UNTOUCHED. A 404 that had nevertheless mutated the row would
        // be worse than a leak, so the state is checked rather than assumed from the status code.
        var asOwner = await CallAsync(factory, OrgB, Admin,
            "GET", $"/v1/connectors/{foreignConnector}");
        asOwner.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await asOwner.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("data").GetProperty("enabled").GetBoolean()
            .Should().BeTrue("the cross-tenant disable must not have taken effect");
    }

    /// <summary>
    /// The write-shaped Manage action, since disable and update take different paths through the
    /// service and only one of them was covered above.
    /// </summary>
    [Fact]
    public async Task ManageClass_UpdateCannotReachAnotherTenantsConnector()
    {
        using var factory = new ApiWebApplicationFactory();

        var ownConnector = await RegisterAsync(factory, OrgA);
        var foreignConnector = await RegisterAsync(factory, OrgB);

        var body = JsonContent.Create(new { polling_interval_sec = 120 });

        // POSITIVE CONTROL.
        var ownClient = factory.CreateClientForOrg(OrgA, Admin);
        var own = await ownClient.PutAsync($"/v1/connectors/{ownConnector}", body);
        own.StatusCode.Should().Be(HttpStatusCode.OK);

        var foreign = await ownClient.PutAsync(
            $"/v1/connectors/{foreignConnector}",
            JsonContent.Create(new { polling_interval_sec = 999 }));
        var missing = await ownClient.PutAsync(
            $"/v1/connectors/{Guid.NewGuid()}",
            JsonContent.Create(new { polling_interval_sec = 999 }));

        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCodeAsync(foreign)).Should().Be(await ErrorCodeAsync(missing));

        // The foreign connector kept its own value.
        var asOwner = await CallAsync(factory, OrgB, Admin,
            "GET", $"/v1/connectors/{foreignConnector}");
        using var doc = JsonDocument.Parse(await asOwner.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("data").GetProperty("polling_interval_sec").GetInt32()
            .Should().NotBe(999, "a cross-tenant update must not have applied");
    }

    // ── The three classes agree with each other ───────────────────────────────

    /// <summary>
    /// Read, Operate and Manage must all answer a cross-tenant target the same way. A class that
    /// answered differently would let a caller probe one route to learn about another.
    /// </summary>
    [Fact]
    public async Task AllThreeCapabilityClasses_AnswerCrossTenantIdentically()
    {
        using var factory = new ApiWebApplicationFactory();
        var foreignConnector = await RegisterAsync(factory, OrgB);

        var read = await CallAsync(factory, OrgA, Admin,
            "GET", $"/v1/connectors/{foreignConnector}");
        var operate = await CallAsync(factory, OrgA, Admin,
            "POST", $"/v1/connectors/{foreignConnector}/test-connection");
        var manage = await CallAsync(factory, OrgA, Admin,
            "POST", $"/v1/connectors/{foreignConnector}/disable");

        read.StatusCode.Should().Be(HttpStatusCode.NotFound);
        operate.StatusCode.Should().Be(HttpStatusCode.NotFound);
        manage.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var codes = new[]
        {
            await ErrorCodeAsync(read),
            await ErrorCodeAsync(operate),
            await ErrorCodeAsync(manage),
        };
        codes.Should().AllBe(codes[0], "every capability class must give the same not-found answer");
    }
}
