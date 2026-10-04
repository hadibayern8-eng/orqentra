using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors;

namespace OrqentraApi.Controllers;

/// <summary>
/// AC-0 — <c>GET /v1/connector-types</c>: the connector registration catalog for the Add Connector workflow.
///
/// <c>ConnectorManage</c>, like the registration it exists to power. Read only: no database, Vault, source system or
/// scheduler is touched, and nothing about a tenant or a connector instance is returned. <c>POST /v1/connectors</c>
/// remains the sole, unchanged authority on what a registration may contain.
/// </summary>
[ApiController]
[Route("v1/connector-types")]
[Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
public sealed class ConnectorTypesController(ConnectorTypeCatalog catalog) : ControllerBase
{
    [HttpGet]
    public IActionResult List() => Ok(ResponseHelper.Ok(catalog.List(), HttpContext));
}
