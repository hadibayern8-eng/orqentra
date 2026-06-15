namespace OrqentraApi.Connectors.Odoo.Adapters;

/// <summary>
/// Static helpers for extracting typed values from a raw Odoo record dictionary.
/// Records are returned by FetchRecordsAsync as Dictionary&lt;string, object?&gt; where:
///   - integer fields are boxed int
///   - string/date fields are boxed string
///   - float/decimal fields are boxed double
///   - boolean fields are boxed bool
///   - many2one fields are object[] { int id, string name }  (or null when unset)
///   - missing fields produce the safe zero/empty default
/// </summary>
public static class OdooRecordReader
{
    public static int GetInt(IReadOnlyDictionary<string, object?> r, string key)
    {
        if (!r.TryGetValue(key, out var v) || v is null) return 0;
        return v switch
        {
            int i    => i,
            long l   => (int)l,
            double d => (int)d,
            string s => int.TryParse(s, out var p) ? p : 0,
            _        => 0,
        };
    }

    public static string GetStr(IReadOnlyDictionary<string, object?> r, string key)
    {
        if (!r.TryGetValue(key, out var v) || v is null) return "";
        return v switch
        {
            string s => s,
            bool b   => b.ToString().ToLowerInvariant(),
            _        => v.ToString() ?? "",
        };
    }

    public static double GetDouble(IReadOnlyDictionary<string, object?> r, string key)
    {
        if (!r.TryGetValue(key, out var v) || v is null) return 0.0;
        return v switch
        {
            double d => d,
            int i    => (double)i,
            long l   => (double)l,
            string s => double.TryParse(s, System.Globalization.NumberStyles.Float,
                             System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : 0.0,
            _        => 0.0,
        };
    }

    public static bool GetBool(IReadOnlyDictionary<string, object?> r, string key)
    {
        if (!r.TryGetValue(key, out var v) || v is null) return false;
        return v switch
        {
            bool b   => b,
            int i    => i != 0,
            string s => s == "true" || s == "1",
            _        => false,
        };
    }

    /// <summary>Returns the integer id of a many2one field, or 0 when unset.</summary>
    public static int GetM2OId(IReadOnlyDictionary<string, object?> r, string key)
    {
        if (!r.TryGetValue(key, out var v) || v is null) return 0;
        if (v is object[] arr && arr.Length >= 1)
            return arr[0] is int id ? id : 0;
        return 0;
    }

    /// <summary>Returns the display name of a many2one field, or "" when unset.</summary>
    public static string GetM2OName(IReadOnlyDictionary<string, object?> r, string key)
    {
        if (!r.TryGetValue(key, out var v) || v is null) return "";
        if (v is object[] arr && arr.Length >= 2)
            return arr[1] as string ?? "";
        return "";
    }

    /// <summary>Returns true if the field is missing or null (useful for optional fields).</summary>
    public static bool IsMissing(IReadOnlyDictionary<string, object?> r, string key)
        => !r.TryGetValue(key, out var v) || v is null;

    /// <summary>
    /// Builds a field list by taking the union of required fields (always included) and
    /// optional fields (only when present in availableFields). Fields not present in
    /// availableFields are silently skipped — the adapter must handle missing keys.
    /// </summary>
    public static IReadOnlyList<string> IntersectFields(
        IReadOnlyList<string> required,
        IReadOnlyList<string> optional,
        IReadOnlySet<string>  available)
    {
        var result = new List<string>(required);
        if (available.Count == 0)
        {
            // Discovery not available for this field set — include everything and let Odoo filter
            result.AddRange(optional);
        }
        else
        {
            foreach (var f in optional)
                if (available.Contains(f))
                    result.Add(f);
        }
        return result;
    }
}
