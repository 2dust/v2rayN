using System.IO.Compression;

namespace ServiceLib.Common;

internal static class ZipEntryUtils
{
    public static void ExtractToFile(ZipArchiveEntry entry, string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
        {
            entry.ExtractToFile(path, true);
            return;
        }

        // macOS can cache the previous code signature on the inode. Stage beside the
        // destination so rename replaces the inode without rewriting a running binary.
        var tempPath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var temp = new FileStream(tempPath, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        try
        {
            using (temp)
            {
                using var input = entry.Open();
                input.CopyTo(temp);
                if (temp.Length != entry.Length)
                {
                    throw new InvalidDataException(entry.FullName);
                }
            }

            var mode = File.GetUnixFileMode(path) & ~(UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit);
            File.SetUnixFileMode(tempPath, mode);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
