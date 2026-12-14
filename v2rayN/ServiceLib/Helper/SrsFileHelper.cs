namespace ServiceLib.Helper;

public static class SrsFileHelper
{
    public static bool IsSafeRuleSetSegment(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value is not ("." or "..")
            && !value.Contains('/')
            && !value.Contains('\\')
            && !value.Contains(':')
            && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && string.Equals(value, value.TrimEnd(' ', '.'), StringComparison.Ordinal)
            && Path.GetFileName(value) == value;
    }

    public static bool TryGetManagedSrsPath(string srsDirectory, string type, string srsName, out string targetPath)
    {
        if (!IsSafeRuleSetSegment(type) || !IsSafeRuleSetSegment(srsName))
        {
            targetPath = string.Empty;
            return false;
        }

        return TryGetManagedSrsPath(srsDirectory, $"{type}-{srsName}", out targetPath);
    }

    public static bool TryGetManagedSrsPath(string srsDirectory, string ruleSetName, out string targetPath)
    {
        targetPath = string.Empty;

        if (string.IsNullOrWhiteSpace(srsDirectory) || !IsSafeRuleSetSegment(ruleSetName))
        {
            return false;
        }

        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(srsDirectory));
        var fullPath = Path.GetFullPath(Path.Combine(directory, $"{ruleSetName}.srs"));
        if (!string.Equals(Path.GetDirectoryName(fullPath), directory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return false;
        }

        targetPath = fullPath;
        return true;
    }

    public static string GetManagedSrsPath(string srsDirectory, string type, string srsName)
    {
        if (!IsSafeRuleSetSegment(type) || !IsSafeRuleSetSegment(srsName))
        {
            throw new InvalidDataException("A GeoFiles rule-set name is not a safe file name.");
        }

        if (!TryGetManagedSrsPath(srsDirectory, $"{type}-{srsName}", out var targetPath))
        {
            throw new InvalidDataException("A GeoFiles rule-set path escapes the managed rules directory.");
        }

        return targetPath;
    }
}
