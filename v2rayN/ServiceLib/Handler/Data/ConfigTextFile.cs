namespace ServiceLib.Handler.Data;

public sealed class ConfigTextFile(string filePath)
{
    private const int ConflictLimit = 3;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private string? _lastContent;

    public string FilePath { get; } = filePath;

    public string? Read()
    {
        _lastContent = EmbedUtils.LoadResource(FilePath);
        return _lastContent;
    }

    public async Task SaveAsync(string content)
    {
        await _saveLock.WaitAsync();
        try
        {
            var tempPath = $"{FilePath}_temp";
            await File.WriteAllTextAsync(tempPath, content);
            if (!File.Exists(FilePath))
            {
                // Do not overwrite a file that appeared between the check and the move.
                File.Move(tempPath, FilePath);
                _lastContent = content;
                return;
            }

            // Keep the exact file replaced, including edits made while writing the temporary file.
            // A subdirectory keeps recovery copies out of the normal non-recursive config export.
            var directory = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(FilePath)!, "conflicts"));
            var name = Path.GetFileName(FilePath);
            var backup = Path.Combine(directory.FullName, $"{name}.{Guid.CreateVersion7():N}.bak");
            File.Replace(tempPath, FilePath, backup);
            var previous = _lastContent;
            _lastContent = content;
            try
            {
                var replaced = await File.ReadAllTextAsync(backup);
                if (replaced == previous || replaced == content)
                {
                    File.Delete(backup);
                    return;
                }

                Logging.SaveLog($"External configuration change preserved at {backup}");
                TrimConflicts(directory, name, backup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logging.SaveLog($"Could not inspect or clean configuration backup {backup}", ex);
            }
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private static void TrimConflicts(DirectoryInfo directory, string name, string latest)
    {
        // Version 7 GUIDs sort by creation time. Only prune files with our exact naming scheme.
        var prefix = $"{name}.";
        var older = directory.EnumerateFiles($"{prefix}*.bak")
            .Where(f => f.FullName != latest && f.Name.StartsWith(prefix, StringComparison.Ordinal)
                && f.Name.Length == prefix.Length + 32 + ".bak".Length
                && Guid.TryParseExact(f.Name.AsSpan(prefix.Length, 32), "N", out var id)
                && id.Version == 7)
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(ConflictLimit - 1);
        foreach (var file in older)
        {
            file.Delete();
        }
    }
}
