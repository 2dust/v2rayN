namespace ServiceLib.Models.Dto;

public sealed class ProxyBypassItem(string address)
{
    public string Address { get; } = address;
    public bool IsSelected { get; set; }

    public static List<ProxyBypassItem> Preview(string? current, string? system)
    {
        return Missing(current, Split(system)).Select(item => new ProxyBypassItem(item)).ToList();
    }

    public static string AppendSelected(string current, IEnumerable<ProxyBypassItem> preview)
    {
        // The user may have edited the exceptions while the preview was open.
        var additions = Missing(current, preview.Where(item => item.IsSelected).Select(item => item.Address));
        var suffix = string.Join(';', additions);
        if (suffix.Length == 0)
        {
            return current;
        }

        var separator = string.IsNullOrWhiteSpace(current) || current.TrimEnd().EndsWith(';') ? "" : ";";
        return current + separator + suffix;
    }

    private static IEnumerable<string> Missing(string? current, IEnumerable<string> candidates)
    {
        // The separate bypass-local-addresses switch controls <local>.
        var seen = new HashSet<string>(Split(current), StringComparer.OrdinalIgnoreCase) { "<local>" };
        return candidates.Where(seen.Add);
    }

    private static string[] Split(string? value)
    {
        return (value ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }
}
