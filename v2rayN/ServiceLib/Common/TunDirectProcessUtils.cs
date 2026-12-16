using System.Text;

namespace ServiceLib.Common;

/// <summary>
/// Helpers for the TUN "direct apps" list (apps that bypass the proxy while TUN is enabled).
/// An entry can be an exe name (game.exe / game), a full exe path, or a folder (every exe inside it).
/// </summary>
public static class TunDirectProcessUtils
{
    public static List<string> Normalize(IEnumerable<string>? items)
    {
        var result = new List<string>();
        if (items == null)
        {
            return result;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in items)
        {
            var item = raw?.Trim().Trim('"').Trim();
            if (string.IsNullOrEmpty(item) || item.StartsWith('#'))
            {
                continue;
            }
            if (seen.Add(item))
            {
                result.Add(item);
            }
        }
        return result;
    }

    public static List<string> ParseText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        // Split on new lines only: paths may contain commas
        return Normalize(text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }

    public static bool IsPath(string item)
    {
        return item.Contains('\\') || item.Contains('/');
    }

    public static bool IsFolder(string item)
    {
        if (!IsPath(item))
        {
            return false;
        }
        if (item.EndsWith('\\') || item.EndsWith('/'))
        {
            return true;
        }
        try
        {
            return Directory.Exists(item);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Builds case-insensitive sing-box process_path_regex patterns (Go RE2 syntax).
    /// </summary>
    public static List<string> ToSingboxRegex(IEnumerable<string>? items)
    {
        var result = new List<string>();
        foreach (var item in Normalize(items))
        {
            if (!IsPath(item))
            {
                // exe name: match the file name of any path, ".exe" optional
                var name = item;
                var hasExe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                if (hasExe)
                {
                    name = name[..^4];
                }
                result.Add($@"(?i)(^|[\\/]){Escape(name)}(\.exe)?$");
                continue;
            }

            var path = Utils.IsWindows() ? item.Replace('/', '\\') : item;
            var sep = Utils.IsWindows() ? @"\\" : "/";
            if (IsFolder(item))
            {
                path = path.TrimEnd('\\', '/');
                result.Add($"(?i)^{Escape(path)}{sep}");
            }
            else
            {
                result.Add($"(?i)^{Escape(path)}$");
            }
        }
        return result;
    }

    private static string Escape(string text)
    {
        const string special = @"\.+*?()|[]{}^$";
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (special.Contains(c))
            {
                sb.Append('\\');
            }
            sb.Append(c);
        }
        return sb.ToString();
    }
}
