namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Strips well-known trailing path segments from an Odoo base URL so all
/// derived endpoint paths are constructed from a clean root.
/// </summary>
public static class OdooUrlNormalizer
{
    private static readonly string[] KnownSuffixes =
    [
        "/web/database/selector",
        "/web/database/manager",
        "/web/login",
        "/web",
    ];

    public static string Normalize(string url)
    {
        url = url.Trim().TrimEnd('/');

        foreach (var suffix in KnownSuffixes)
        {
            if (url.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                url = url[..^suffix.Length].TrimEnd('/');
                break;
            }
        }

        return url;
    }
}
