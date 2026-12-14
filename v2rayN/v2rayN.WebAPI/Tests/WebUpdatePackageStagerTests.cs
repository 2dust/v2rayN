using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

public class WebUpdatePackageStagerTests
{
    [Test]
    public async Task LegacyProductIdentityIsRejectedWithManualReinstallInstruction()
    {
        var rejected = false;
        try
        {
            _ = WebUpdatePackageStager.ParseManifest("{\"product\":\"v2rayN.Web\"}");
        }
        catch (InvalidDataException exception)
        {
            rejected = exception.Message.Contains("manual installation of v2rayN.WebAPI", StringComparison.Ordinal);
        }
        await rejected.Should().BeTrue();
    }

    [Test]
    public async Task OfficialVersionChannelHandlesOlderNewerEqualPrereleaseAndLegacyBuilds()
    {
        await WebUpdatePackageStager.IsUpdateAvailable("7.25.2", "7.25.3", allowPrerelease: false)
            .Should().BeTrue();
        await WebUpdatePackageStager.IsUpdateAvailable("7.25.3", "7.25.3", allowPrerelease: true)
            .Should().BeFalse();
        await WebUpdatePackageStager.IsUpdateAvailable("7.25.3", "7.25.3", allowPrerelease: true,
            currentCommit: "old-build", candidateCommit: "release-build").Should().BeTrue();
        await WebUpdatePackageStager.IsUpdateAvailable("7.25.3", "7.25.3", allowPrerelease: true,
            currentCommit: "same", candidateCommit: "same").Should().BeFalse();
        await WebUpdatePackageStager.IsUpdateAvailable("7.25.3", "7.25.2", allowPrerelease: true)
            .Should().BeFalse();
        await WebUpdatePackageStager.IsUpdateAvailable("0.0.0-dev", "7.25.3", allowPrerelease: false)
            .Should().BeTrue();
        // Development identities are older than the official releases they track.
        await WebUpdatePackageStager.IsUpdateAvailable("7.25.3-dev.2", "7.25.3", allowPrerelease: true)
            .Should().BeTrue();
        // Migration from the retired web-v/-web.N channel: a legacy build upgrades to the official tag,
        // and an official build is never "updated" back to a legacy prerelease.
        await WebUpdatePackageStager.IsUpdateAvailable("7.25.2-web.5", "7.25.3", allowPrerelease: false)
            .Should().BeTrue();
        await WebUpdatePackageStager.IsUpdateAvailable("7.25.3", "7.25.3-web.1", allowPrerelease: true)
            .Should().BeFalse();
        await WebUpdatePackageStager.IsUpdateAvailable("not-a-version", "7.25.3", allowPrerelease: true)
            .Should().BeFalse();
        await WebUpdatePackageStager.ShouldConsiderRelease(isPrerelease: false, allowPrerelease: false).Should().BeTrue();
        await WebUpdatePackageStager.ShouldConsiderRelease(isPrerelease: true, allowPrerelease: false).Should().BeFalse();
        await WebUpdatePackageStager.ShouldConsiderRelease(isPrerelease: true, allowPrerelease: true).Should().BeTrue();

        var build = WebBuildIdentity.Current;
        await WebUpdatePackageStager.IsValidVersion(build.Version).Should().BeTrue();
        await WebReleaseChannel.IsValidRepository(build.Repository).Should().BeTrue();
        await string.IsNullOrWhiteSpace(build.Rid).Should().BeFalse();
    }

    [Test]
    public async Task ManifestRequiresWebProductHttpsAssetsAndAnExactRid()
    {
        var manifest = new WebUpdateManifest("v2rayN.WebAPI", "7.25.3", "0123456789abcdef", "2026-09-28T00:00:00Z",
        [
            new WebUpdatePackage("linux-x64", "v2rayN-linux-64-WebAPI-update.zip",
                "https://github.com/2dust/v2rayN/releases/download/7.25.3/v2rayN-linux-64-WebAPI-update.zip",
                new string('a', 64), 1234),
            new WebUpdatePackage("linux-arm64", "v2rayN-linux-arm64-WebAPI-update.zip",
                "https://github.com/2dust/v2rayN/releases/download/7.25.3/v2rayN-linux-arm64-WebAPI-update.zip",
                new string('b', 64), 2345),
            new WebUpdatePackage("win-x64", "v2rayN-windows-64-WebAPI-update.zip",
                "https://github.com/2dust/v2rayN/releases/download/7.25.3/v2rayN-windows-64-WebAPI-update.zip",
                new string('c', 64), 3456),
            new WebUpdatePackage("linux-riscv64", "v2rayN-linux-riscv64-WebAPI-update.zip",
                "https://github.com/2dust/v2rayN/releases/download/7.25.3/v2rayN-linux-riscv64-WebAPI-update.zip",
                new string('d', 64), 4567),
            new WebUpdatePackage("linux-loongarch64", "v2rayN-linux-loong64-WebAPI-update.zip",
                "https://github.com/2dust/v2rayN/releases/download/7.25.3/v2rayN-linux-loong64-WebAPI-update.zip",
                new string('e', 64), 5678),
            new WebUpdatePackage("win-arm64", "v2rayN-windows-arm64-WebAPI-update.zip",
                "https://github.com/2dust/v2rayN/releases/download/7.25.3/v2rayN-windows-arm64-WebAPI-update.zip",
                new string('f', 64), 6789),
        ]);
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var parsed = WebUpdatePackageStager.ParseManifest(json);
        await parsed.Version.Should().BeEqualTo("7.25.3");
        await WebUpdatePackageStager.RequirePackage(parsed, "linux-x64").Rid.Should().BeEqualTo("linux-x64");
        await WebUpdatePackageStager.RequirePackage(parsed, "linux-arm64").Rid.Should().BeEqualTo("linux-arm64");
        await WebUpdatePackageStager.RequirePackage(parsed, "win-x64").Rid.Should().BeEqualTo("win-x64");
        await WebUpdatePackageStager.RequirePackage(parsed, "win-arm64").Rid.Should().BeEqualTo("win-arm64");
        await WebReleaseChannel.IsTrustedAssetUrl(parsed.Packages[0].Url, "2dust/v2rayN", parsed.Version, parsed.Packages[0].Asset)
            .Should().BeTrue();

        foreach (var rid in new[] { "linux-riscv64", "linux-loongarch64", "linux-unknown64" })
        {
            var wrongRidRejected = false;
            try
            { _ = WebUpdatePackageStager.RequirePackage(parsed, rid); }
            catch (InvalidDataException) { wrongRidRejected = true; }
            await wrongRidRejected.Should().BeTrue();
        }

        var oversized = manifest with
        {
            Packages = [manifest.Packages[0] with { Size = WebUpdatePackageStager.MaximumArchiveBytes + 1 }],
        };
        var oversizedRejected = false;
        try
        {
            _ = WebUpdatePackageStager.ParseManifest(JsonSerializer.Serialize(oversized, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
        catch (InvalidDataException) { oversizedRejected = true; }
        await oversizedRejected.Should().BeTrue();
    }

    [Test]
    [Arguments("linux-riscv64", "riscv64")]
    [Arguments("linux-loongarch64", "loong64")]
    public async Task ManifestRejectsAnUnsafeEntryForAKnownManualPackage(string rid, string arch)
    {
        var asset = $"v2rayN-linux-{arch}-WebAPI-update.zip";
        var manifest = new WebUpdateManifest("v2rayN.WebAPI", "8.0.4", "old-commit", "2026-12-01T00:00:00Z",
        [
            new WebUpdatePackage(rid, asset, $"http://github.com/2dust/v2rayN/releases/download/8.0.4/{asset}",
                new string('a', 64), 1234),
        ]);

        var rejected = false;
        try
        {
            _ = WebUpdatePackageStager.ParseManifest(JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
        catch (InvalidDataException) { rejected = true; }
        await rejected.Should().BeTrue();
    }

    [Test]
    public async Task UnknownRidsInANewerManifestAreIgnoredForForwardCompatibility()
    {
        var manifest = new WebUpdateManifest("v2rayN.WebAPI", "7.25.3", "0123456789abcdef", "2026-09-28T00:00:00Z",
        [
            new WebUpdatePackage("linux-x64", "v2rayN-linux-64-WebAPI-update.zip",
                "https://github.com/2dust/v2rayN/releases/download/7.25.3/v2rayN-linux-64-WebAPI-update.zip",
                new string('a', 64), 1234),
            new WebUpdatePackage("linux-future64", "", "", "", 0),
        ]);
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var parsed = WebUpdatePackageStager.ParseManifest(json);

        await WebUpdatePackageStager.RequirePackage(parsed, "linux-x64").Rid.Should().BeEqualTo("linux-x64");
        var unknownRejected = false;
        try
        { _ = WebUpdatePackageStager.RequirePackage(parsed, "linux-future64"); }
        catch (InvalidDataException) { unknownRejected = true; }
        await unknownRejected.Should().BeTrue();
    }

    [Test]
    public async Task NativeExecutableChecksEnforceTheDeclaredArchitecture()
    {
        using var directory = new TemporaryDirectory();
        foreach (var (rid, machine) in new[]
        {
            ("linux-x64", 62), ("linux-arm64", 183),
        })
        {
            var matching = Path.Combine(directory.Path, $"elf-{rid}");
            await File.WriteAllBytesAsync(matching, BuildElfImage(machine));
            WebUpdatePackageStager.RequireNativeExecutable(matching, rid);

            var mismatched = Path.Combine(directory.Path, $"elf-wrong-{rid}");
            await File.WriteAllBytesAsync(mismatched, BuildElfImage(machine == 62 ? 183 : 62));
            var rejected = false;
            try
            { WebUpdatePackageStager.RequireNativeExecutable(mismatched, rid); }
            catch (InvalidDataException) { rejected = true; }
            await rejected.Should().BeTrue();
        }

        foreach (var (rid, machine) in new[] { ("win-x64", 0x8664), ("win-arm64", 0xAA64) })
        {
            var matching = Path.Combine(directory.Path, $"pe-{rid}.exe");
            await File.WriteAllBytesAsync(matching, BuildPeImage((ushort)machine));
            WebUpdatePackageStager.RequireNativeExecutable(matching, rid);

            var mismatched = Path.Combine(directory.Path, $"pe-wrong-{rid}.exe");
            await File.WriteAllBytesAsync(mismatched, BuildPeImage((ushort)(machine == 0x8664 ? 0xAA64 : 0x8664)));
            var rejected = false;
            try
            { WebUpdatePackageStager.RequireNativeExecutable(mismatched, rid); }
            catch (InvalidDataException) { rejected = true; }
            await rejected.Should().BeTrue();
        }
    }

    private static byte[] BuildElfImage(int machine)
    {
        var image = new byte[128];
        new byte[] { 0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1 }.CopyTo(image, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(18), (ushort)machine);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(52), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(54), 56);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(56), 1);
        return image;
    }

    private static byte[] BuildPeImage(ushort machine)
    {
        var image = new byte[512];
        image[0] = (byte)'M';
        image[1] = (byte)'Z';
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x3C), 128);
        new byte[] { (byte)'P', (byte)'E', 0, 0 }.CopyTo(image, 128);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(132), machine);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(134), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(148), 240);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(150), 0x0002);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(152), 0x020B);
        return image;
    }

    [Test]
    public async Task AppOnlyZipPackageIsVerifiedAndExtractedForItsExactIdentity()
    {
        using var directory = new TemporaryDirectory();
        var archive = Path.Combine(directory.Path, "web-app.zip");
        var identity = new WebUpdatePackageIdentity("v2rayN.WebAPI", "7.25.3", "0123456789abcdef", "2026-09-28T01:00:00Z", "linux-x64");
        await WriteArchiveAsync(archive,
        [
            ("v2rayN.WebAPI", NativeExecutableFixture()),
            ("v2rayN.WebAPI.build.json", JsonSerializer.SerializeToUtf8Bytes(identity, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
        ]);
        var manifest = CreateManifest(archive, identity.Version, identity.Commit, "linux-x64", identity.BuildDate);
        var package = manifest.Packages[0];

        var extracted = Path.Combine(directory.Path, "stage");
        var actualIdentity = await WebUpdatePackageStager.VerifyAndExtractAsync(
            archive, extracted, manifest, package, CancellationToken.None);
        await actualIdentity.Should().BeEqualTo(identity);
        await File.Exists(Path.Combine(extracted, "bin", "xray", "xray")).Should().BeFalse();
        await File.Exists(Path.Combine(extracted, "guiConfigs", "guiNConfig.json")).Should().BeFalse();
        await File.Exists(Path.Combine(extracted, "WebAPIData", "WebAPI-auth.json")).Should().BeFalse();
        await Directory.GetFiles(extracted, "*", SearchOption.AllDirectories).Length.Should().BeEqualTo(2);
    }

    [Test]
    [Arguments("linux-riscv64", 243)]
    [Arguments("linux-loongarch64", 258)]
    public async Task ManualReleaseCannotBeStagedAsSelfUpdate(string rid, int machine)
    {
        using var directory = new TemporaryDirectory();
        var archive = Path.Combine(directory.Path, "web-app.zip");
        var identity = new WebUpdatePackageIdentity("v2rayN.WebAPI", "8.0.4", "old-commit", "2026-12-01T00:00:00Z", rid);
        await WriteArchiveAsync(archive,
        [
            ("v2rayN.WebAPI", BuildElfImage(machine)),
            ("v2rayN.WebAPI.build.json", JsonSerializer.SerializeToUtf8Bytes(identity, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
        ]);
        var manifest = CreateManifest(archive, identity.Version, identity.Commit, rid, identity.BuildDate);
        var destination = Path.Combine(directory.Path, "stage");

        await ExpectInvalidDataAsync(() => WebUpdatePackageStager.VerifyAndExtractAsync(
            archive, destination, manifest, manifest.Packages[0], CancellationToken.None));

        await Directory.Exists(destination).Should().BeFalse();
    }

    [Test]
    public async Task WindowsAppOnlyZipRequiresAndExtractsAnX64PeExecutable()
    {
        using var directory = new TemporaryDirectory();
        var archive = Path.Combine(directory.Path, "web-app-win.zip");
        var identity = new WebUpdatePackageIdentity("v2rayN.WebAPI", "7.25.4", "windows-commit",
            "2026-10-09T00:00:00Z", "win-x64");
        await WriteArchiveAsync(archive,
        [
            ("v2rayN.WebAPI.exe", WindowsExecutableFixture()),
            ("v2rayN.WebAPI.build.json", JsonSerializer.SerializeToUtf8Bytes(identity, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
        ]);
        var manifest = CreateManifest(archive, identity.Version, identity.Commit, identity.Rid, identity.BuildDate);
        var extracted = Path.Combine(directory.Path, "windows-stage");

        var actualIdentity = await WebUpdatePackageStager.VerifyAndExtractAsync(
            archive, extracted, manifest, manifest.Packages[0], CancellationToken.None);

        await actualIdentity.Should().BeEqualTo(identity);
        await File.Exists(Path.Combine(extracted, "v2rayN.WebAPI.exe")).Should().BeTrue();
        await File.Exists(Path.Combine(extracted, "v2rayN.WebAPI")).Should().BeFalse();
        await Directory.GetFiles(extracted, "*", SearchOption.AllDirectories).Length.Should().BeEqualTo(2);
    }

    [Test]
    public async Task ChecksumMismatchCorruptArchiveWrongRidAndMissingExecutableAreRejected()
    {
        using var directory = new TemporaryDirectory();
        var identity = new WebUpdatePackageIdentity("v2rayN.WebAPI", "7.25.4", "abcdef0123456789", "2026-09-28T02:00:00Z", "linux-x64");
        var archive = Path.Combine(directory.Path, "good.zip");
        await WriteArchiveAsync(archive,
        [
            ("v2rayN.WebAPI", NativeExecutableFixture()),
            ("v2rayN.WebAPI.build.json", JsonSerializer.SerializeToUtf8Bytes(identity, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
        ]);
        var manifest = CreateManifest(archive, identity.Version, identity.Commit, "linux-x64", identity.BuildDate);
        var damaged = Path.Combine(directory.Path, "damaged.zip");
        var bytes = await File.ReadAllBytesAsync(archive);
        bytes[^1] ^= 0x01;
        await File.WriteAllBytesAsync(damaged, bytes);
        await ExpectInvalidDataAsync(() => WebUpdatePackageStager.VerifyAndExtractAsync(
            damaged, Path.Combine(directory.Path, "checksum-failure"), manifest, manifest.Packages[0], CancellationToken.None));

        await ExpectInvalidDataAsync(() => WebUpdatePackageStager.VerifyAndExtractAsync(
            archive, Path.Combine(directory.Path, "wrong-rid"), manifest,
            manifest.Packages[0] with { Rid = "linux-arm64" }, CancellationToken.None));

        var missingExecutableArchive = Path.Combine(directory.Path, "missing.zip");
        await WriteArchiveAsync(missingExecutableArchive,
        [
            ("v2rayN.WebAPI.build.json", JsonSerializer.SerializeToUtf8Bytes(identity, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
        ]);
        var missingManifest = CreateManifest(missingExecutableArchive, identity.Version, identity.Commit, "linux-x64", identity.BuildDate);
        await ExpectInvalidDataAsync(() => WebUpdatePackageStager.VerifyAndExtractAsync(
            missingExecutableArchive, Path.Combine(directory.Path, "missing-executable"), missingManifest,
            missingManifest.Packages[0], CancellationToken.None));
    }

    [Test]
    public async Task ZipTraversalLinksDuplicatesAndUnexpectedEntriesAreRejected()
    {
        using var directory = new TemporaryDirectory();
        var identity = new WebUpdatePackageIdentity("v2rayN.WebAPI", "7.25.5", "0123abcdef", "2026-09-28T03:00:00Z", "linux-x64");
        var identityJson = JsonSerializer.SerializeToUtf8Bytes(identity, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        foreach (var entryName in new[]
        {
            "../escape", "/absolute", "extra/../escape",
            ".env", ".env.example", "extra/.env", "extra/.env.example",
        })
        {
            var archive = Path.Combine(directory.Path, Guid.NewGuid().ToString("N") + ".zip");
            await WriteArchiveAsync(archive, [(entryName, Encoding.UTF8.GetBytes("nope"))]);
            var manifest = CreateManifest(archive, identity.Version, identity.Commit, "linux-x64", identity.BuildDate);
            await ExpectInvalidDataAsync(() => WebUpdatePackageStager.VerifyAndExtractAsync(
                archive, Path.Combine(directory.Path, Guid.NewGuid().ToString("N")), manifest,
                manifest.Packages[0], CancellationToken.None));
        }

        var symlinkArchive = Path.Combine(directory.Path, "symlink.zip");
        await WriteSymlinkAsync(symlinkArchive, "extra/marker.dat", "../../outside");
        var symlinkManifest = CreateManifest(symlinkArchive, identity.Version, identity.Commit, "linux-x64", identity.BuildDate);
        await ExpectInvalidDataAsync(() => WebUpdatePackageStager.VerifyAndExtractAsync(
            symlinkArchive, Path.Combine(directory.Path, "symlink-stage"), symlinkManifest,
            symlinkManifest.Packages[0], CancellationToken.None));

        var duplicateArchive = Path.Combine(directory.Path, "duplicate.zip");
        await WriteArchiveAsync(duplicateArchive,
        [
            ("v2rayN.WebAPI", NativeExecutableFixture()),
            ("v2rayN.WebAPI.build.json", identityJson),
            ("v2rayN.WebAPI.build.json", identityJson),
        ]);
        var duplicateManifest = CreateManifest(duplicateArchive, identity.Version, identity.Commit, "linux-x64", identity.BuildDate);
        await ExpectInvalidDataAsync(() => WebUpdatePackageStager.VerifyAndExtractAsync(
            duplicateArchive, Path.Combine(directory.Path, "duplicate-stage"), duplicateManifest,
            duplicateManifest.Packages[0], CancellationToken.None));

        var unexpectedArchive = Path.Combine(directory.Path, "unexpected.zip");
        await WriteArchiveAsync(unexpectedArchive,
        [
            ("v2rayN.WebAPI", NativeExecutableFixture()),
            ("v2rayN.WebAPI.build.json", identityJson),
            ("extra/marker.dat", Encoding.UTF8.GetBytes("UNEXPECTED_FILE_TEST")),
        ]);
        var unexpectedManifest = CreateManifest(unexpectedArchive, identity.Version, identity.Commit, "linux-x64", identity.BuildDate);
        await ExpectInvalidDataAsync(() => WebUpdatePackageStager.VerifyAndExtractAsync(
            unexpectedArchive, Path.Combine(directory.Path, "unexpected-stage"), unexpectedManifest,
            unexpectedManifest.Packages[0], CancellationToken.None));
    }

    [Test]
    public async Task ScriptsTruncatedImagesAndWrongArchitectureCannotReachProcessReplacement()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "candidate");
        foreach (var image in new[] { Encoding.UTF8.GetBytes("#!/bin/sh\nexit 1\n"), NativeExecutableFixture()[..64], NativeExecutableFixture(183) })
        {
            await File.WriteAllBytesAsync(path, image);
            var rejected = false;
            try
            { WebUpdatePackageStager.RequireNativeExecutable(path, "linux-x64"); }
            catch (InvalidDataException) { rejected = true; }
            await rejected.Should().BeTrue();
        }
        await File.WriteAllBytesAsync(path, NativeExecutableFixture());
        WebUpdatePackageStager.RequireNativeExecutable(path, "linux-x64");
    }

    [Test]
    public async Task WindowsExecutableMustBePe32PlusAmd64()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "candidate.exe");
        foreach (var image in new[]
        {
            Encoding.UTF8.GetBytes("MZ but not a PE executable"),
            WindowsExecutableFixture(machine: 0x014C),
            WindowsExecutableFixture(optionalHeaderMagic: 0x010B),
            WindowsExecutableFixture()[..80],
        })
        {
            await File.WriteAllBytesAsync(path, image);
            var rejected = false;
            try
            { WebUpdatePackageStager.RequireNativeExecutable(path, "win-x64"); }
            catch (InvalidDataException) { rejected = true; }
            await rejected.Should().BeTrue();
        }
        await File.WriteAllBytesAsync(path, WindowsExecutableFixture());
        WebUpdatePackageStager.RequireNativeExecutable(path, "win-x64");
    }

    private static byte[] NativeExecutableFixture(ushort machine = 62)
    {
        var image = new byte[120]; // Minimal ELF/program-table fixture, never executed.
        new byte[] { 0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1 }.CopyTo(image, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(16), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(18), machine);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(52), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(54), 56);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(56), 1);
        return image;
    }

    private static byte[] WindowsExecutableFixture(ushort machine = 0x8664, ushort optionalHeaderMagic = 0x020B)
    {
        var image = new byte[512]; // Minimal PE32+ AMD64 image fixture, never executed.
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0), 0x5A4D);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x3C), 128);
        "PE\0\0"u8.CopyTo(image.AsSpan(128));
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(132), machine);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(134), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(148), 240);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(150), 0x0002);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(152), optionalHeaderMagic);
        return image;
    }

    private static WebUpdateManifest CreateManifest(string archive, string version, string commit, string rid, string buildDate)
    {
        using var stream = File.OpenRead(archive);
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        var asset = WebUpdatePackageStager.AppOnlyAssetName(rid)
            ?? throw new InvalidOperationException($"No app-only asset for {rid}.");
        return new WebUpdateManifest("v2rayN.WebAPI", version, commit, buildDate,
        [new WebUpdatePackage(rid, asset,
            $"https://github.com/2dust/v2rayN/releases/download/{version}/{asset}",
            hash, new FileInfo(archive).Length)]);
    }

    private static async Task WriteArchiveAsync(string path, IReadOnlyList<(string Name, byte[] Content)> files)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var item in files)
        {
            var entry = archive.CreateEntry(item.Name, CompressionLevel.SmallestSize);
            await using var stream = entry.Open();
            await stream.WriteAsync(item.Content);
        }
    }

    private static async Task WriteSymlinkAsync(string path, string name, string target)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry(name);
        entry.ExternalAttributes = (0xA000 | 0x1FF) << 16;
        await using var stream = entry.Open();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(target));
    }

    private static async Task ExpectInvalidDataAsync(Func<Task<WebUpdatePackageIdentity>> action)
    {
        var rejected = false;
        try
        { _ = await action(); }
        catch (InvalidDataException) { rejected = true; }
        await rejected.Should().BeTrue();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"v2rayn-WebAPI-package-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
