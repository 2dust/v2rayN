namespace ServiceLib.Tests.Handler;

public class ConfigTextFileTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    [After(Test)]
    public void Cleanup() => _directory.Delete(true);

    [Test]
    public async Task ExternalEditIsPreservedOnceEvenWhenSizeAndTimestampMatch()
    {
        var path = Path.Combine(_directory.FullName, "guiNConfig.json");
        var file = new ConfigTextFile(path);
        await File.WriteAllTextAsync(path, """{"value":1}""");
        var timestamp = File.GetLastWriteTimeUtc(path);
        file.Read();
        await File.WriteAllTextAsync(path, """{"value":2}""");
        File.SetLastWriteTimeUtc(path, timestamp);

        await file.SaveAsync("""{"value":3}""");
        await file.SaveAsync("""{"value":4}""");

        var backup = _directory.GetFiles("*.bak", SearchOption.AllDirectories).Single();
        await File.ReadAllText(backup.FullName).Should().BeEqualTo("""{"value":2}""");
        await File.ReadAllText(path).Should().BeEqualTo("""{"value":4}""");
    }

    [Test]
    public async Task FirstRunAndOverlappingAppSavesLeaveNoConflicts()
    {
        var file = new ConfigTextFile(Path.Combine(_directory.FullName, "guiNConfig.json"));
        file.Read();
        await Task.WhenAll(file.SaveAsync("one"), file.SaveAsync("two"), file.SaveAsync("three"));
        await _directory.GetFiles("*.bak", SearchOption.AllDirectories).Length.Should().BeEqualTo(0);
        await File.Exists(file.FilePath).Should().BeTrue();
    }

    [Test]
    public async Task FailedReplacementLeavesExternalFileAndBaselineIntact()
    {
        var file = new ConfigTextFile(Path.Combine(_directory.FullName, "guiNConfig.json"));
        await file.SaveAsync("initial");
        await File.WriteAllTextAsync(file.FilePath, "external");
        var blocker = Path.Combine(_directory.FullName, "conflicts");
        await File.WriteAllTextAsync(blocker, "occupied");

        await Assert.That(() => file.SaveAsync("app")).Throws<IOException>();
        await File.ReadAllText(file.FilePath).Should().BeEqualTo("external");
        File.Delete(blocker);
        await file.SaveAsync("app");
        var backup = _directory.GetFiles("*.bak", SearchOption.AllDirectories).Single();
        await File.ReadAllText(backup.FullName).Should().BeEqualTo("external");
    }

    [Test]
    public async Task RetentionKeepsLatestConflictAndIgnoresUnrelatedBackups()
    {
        var file = new ConfigTextFile(Path.Combine(_directory.FullName, "guiNConfig.json"));
        var conflicts = _directory.CreateSubdirectory("conflicts");
        var unrelated = Path.Combine(conflicts.FullName, "guiNConfig.json.manual.bak");
        await File.WriteAllTextAsync(unrelated, "manual");
        for (var i = 0; i < 5; i++)
        {
            await File.WriteAllTextAsync(file.FilePath, $"external-{i}");
            await file.SaveAsync("app");
        }

        var backups = conflicts.GetFiles().Select(f => File.ReadAllText(f.FullName)).ToList();
        await backups.Count.Should().BeEqualTo(4);
        await backups.Contains("external-4").Should().BeTrue();
        await backups.Contains("manual").Should().BeTrue();
    }
}
