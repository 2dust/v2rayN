using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

[NotInParallel]
public class BulkProfileRemovalTests
{
    [Test]
    public async Task DeduplicatingTheRunningProfileMovesTheCoreToAnExistingProfile()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        await harness.SeedProfileAsync("a-older");
        await harness.SeedProfileAsync("b-newer");
        await harness.StartFakeCoreOnAsync("a-older");

        var result = await harness.Runtime.RemoveDuplicateProfilesAsync(string.Empty);

        await result.Success.Should().BeTrue();
        await AssertCoreRunsAsync(harness, "b-newer");
    }

    [Test]
    public async Task RemovingTheRunningProfileAsInvalidMovesTheCoreToAnExistingProfile()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        await harness.SeedProfileAsync("a-failed");
        await harness.SeedProfileAsync("b-working", address: "127.0.0.2");
        await harness.StartFakeCoreOnAsync("a-failed");
        await ProfileExManager.Instance.Init();
        ProfileExManager.Instance.SetTestDelay("a-failed", -1);

        var result = await harness.Runtime.RemoveInvalidProfilesAsync(string.Empty);

        await result.Success.Should().BeTrue();
        await AssertCoreRunsAsync(harness, "b-working");
    }

    [Test]
    public async Task RemovingOtherProfilesDoesNotRestartTheCore()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        await harness.SeedProfileAsync("a-older");
        await harness.SeedProfileAsync("b-newer");
        await harness.StartFakeCoreOnAsync("b-newer");
        harness.Core.ResetCounters();

        await harness.Runtime.RemoveDuplicateProfilesAsync(string.Empty);

        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Core.StopCalls.Should().BeEqualTo(0);
        await AssertCoreRunsAsync(harness, "b-newer");
    }

    private static async Task AssertCoreRunsAsync(RuntimeConsistencyTestHarness harness, string profileId)
    {
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.RunningProfileId.Should().BeEqualTo(profileId);
        await (await harness.Runtime.RestartCoreAsync(CancellationToken.None)).Success.Should().BeTrue();
    }
}
