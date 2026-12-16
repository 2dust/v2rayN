using System.IO.Compression;

namespace ServiceLib.Tests.Common;

public class ZipExtractTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ZipExtractToFile_ShouldReplaceExistingUnixFileOnlyAfterCompleteExtraction(bool truncated)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var archivePath = Path.Combine(dir.FullName, "update.zip");
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("bin/core").Open());
                writer.Write("updated");
            }

            if (truncated)
            {
                // Advertise one more uncompressed byte in the ZIP central directory.
                var bytes = File.ReadAllBytes(archivePath);
                var header = bytes.AsSpan().IndexOf(new byte[] { 0x50, 0x4b, 0x01, 0x02 });
                bytes[header + 24]++;
                File.WriteAllBytes(archivePath, bytes);
            }

            var target = Path.Combine(dir.FullName, "core");
            File.WriteAllText(target, "original");
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.SetUnixFileMode(target, mode);
            using var original = new StreamReader(File.Open(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));

            await FileUtils.ZipExtractToFile(archivePath, dir.FullName, "").Should().BeEqualTo(!truncated);

            await File.ReadAllText(target).Should().BeEqualTo(truncated ? "original" : "updated");
            await original.ReadToEnd().Should().BeEqualTo("original");
            await File.GetUnixFileMode(target).Should().BeEqualTo(mode);
            await dir.GetFiles().Should().HaveCount(2);
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
