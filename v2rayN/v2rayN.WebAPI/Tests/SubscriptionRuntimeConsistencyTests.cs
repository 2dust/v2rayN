using System.Net;
using System.Net.Sockets;
using System.Text;
using ServiceLib.Helper;
using v2rayN.WebAPI.Contracts;
using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

[NotInParallel]
public class SubscriptionRuntimeConsistencyTests
{
    private const string ActiveContent = "trojan://secret@127.0.0.1:443#active";
    private const string ActiveChangedPortContent = "trojan://secret@127.0.0.1:8443#active";
    private const string OtherContent = "trojan://secret2@127.0.0.2:9443#other";

    [Test]
    public async Task SuccessfulRefreshOfActiveSubscriptionReconcilesRunningCore()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.ResetCounters();

        var completed = await RunUpdateAsync(harness, subscriptionId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveContent, runMutation, token));
        await completed.Should().BeTrue();

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await refreshed.IndexId.Should().NotBeEqualTo(oldProfile.IndexId);
        await harness.Config.IndexId.Should().BeEqualTo(refreshed.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
        await harness.Core.StopCalls.Should().BeEqualTo(1);
        await harness.Core.Launches.Single().IndexId.Should().BeEqualTo(refreshed.IndexId);

        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.CurrentProfileId.Should().BeEqualTo(refreshed.IndexId);
        await status.RunningProfileId.Should().BeEqualTo(refreshed.IndexId);
    }

    [Test]
    public async Task RefreshWithUnchangedNodeContentRepointsCoreToNewIndexId()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.ResetCounters();

        var completed = await RunUpdateAsync(harness, subscriptionId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveContent, runMutation, token));

        await completed.Should().BeTrue();
        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await refreshed.IndexId.Should().NotBeEqualTo(oldProfile.IndexId);
        await refreshed.Remarks.Should().BeEqualTo(oldProfile.Remarks);
        await refreshed.Address.Should().BeEqualTo(oldProfile.Address);
        await refreshed.Port.Should().BeEqualTo(oldProfile.Port);
        await refreshed.Password.Should().BeEqualTo(oldProfile.Password);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
        await harness.Core.Launches.Single().IndexId.Should().BeEqualTo(refreshed.IndexId);
        await (await harness.Runtime.GetStatusAsync()).RunningProfileId.Should().BeEqualTo(refreshed.IndexId);
    }

    [Test]
    public async Task RefreshWithChangedNodeParametersLaunchesRefreshedProfile()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.ResetCounters();

        await RunUpdateAsync(harness, subscriptionId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveChangedPortContent, runMutation, token));

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await refreshed.Port.Should().BeEqualTo(8443);
        var launched = harness.Core.Launches.Single();
        await launched.IndexId.Should().BeEqualTo(refreshed.IndexId);
        await launched.Port.Should().BeEqualTo(8443);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.RunningProfileId.Should().BeEqualTo(refreshed.IndexId);
    }

    [Test]
    public async Task RefreshDeletingActiveNodeSelectsValidFallbackProfile()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.ResetCounters();

        await RunUpdateAsync(harness, subscriptionId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, OtherContent, runMutation, token));

        var replacement = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await replacement.IndexId.Should().NotBeEqualTo(oldProfile.IndexId);
        await harness.Config.IndexId.Should().BeEqualTo(replacement.IndexId);
        var launched = harness.Core.Launches.Single();
        await launched.IndexId.Should().BeEqualTo(replacement.IndexId);
        await launched.Address.Should().BeEqualTo(replacement.Address);
        await launched.Port.Should().BeEqualTo(replacement.Port);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.CurrentProfileId.Should().BeEqualTo(replacement.IndexId);
        await status.RunningProfileId.Should().BeEqualTo(replacement.IndexId);
    }

    [Test]
    public async Task RefreshRemovingAllValidNodesStopsCoreWithoutFakingSuccess()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.ResetCounters();

        harness.Runtime.TestHooks!.UpdateSubscriptions = async (_, runMutation, _) =>
        {
            await runMutation(async () =>
            {
                await SQLiteHelper.Instance.DeleteAsync(oldProfile);
                await SQLiteHelper.Instance.ReplaceAsync(new ProfileItem
                {
                    IndexId = NewId("invalid"),
                    ConfigType = EConfigType.Trojan,
                    CoreType = ECoreType.Xray,
                    Remarks = "invalid",
                    Address = "127.0.0.1",
                    Port = 0,
                    Password = "secret",
                    Subid = subscriptionId,
                    IsSub = true,
                });
            }, CancellationToken.None);
            return true;
        };

        var task = harness.Runtime.StartSubscriptionUpdateTask(subscriptionId, false, harness.Operations.ShutdownToken);
        await task!.WaitAsync(TimeSpan.FromSeconds(10));

        await harness.Config.IndexId.Should().BeEqualTo(string.Empty);
        await harness.Core.Running.Should().BeFalse();
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Core.StopCalls.Should().BeEqualTo(1);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeFalse();
        await status.RuntimeState.Should().BeEqualTo("stopped");
        await status.CurrentProfileId.Should().BeNull();
        await status.RunningProfileId.Should().BeNull();
    }

    [Test]
    public async Task RefreshOfUnrelatedSubscriptionDoesNotRestartCore()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var activeSubId = NewId("sub");
        var otherSubId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, activeSubId, ActiveContent);
        var otherProfile = await SeedSubscriptionAsync(harness, otherSubId, OtherContent, select: false);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var content = "trojan://secret3@127.0.0.3:10443#unrelated";
        var completed = await RunUpdateAsync(harness, otherSubId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                otherSubId, content, runMutation, token));

        await completed.Should().BeTrue();
        await harness.Config.IndexId.Should().BeEqualTo(activeProfile.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Core.StopCalls.Should().BeEqualTo(0);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.CurrentProfileId.Should().BeEqualTo(activeProfile.IndexId);
        await status.RunningProfileId.Should().BeEqualTo(activeProfile.IndexId);
        var updatedOther = (await ConfigDbQuery.ProfileItems(otherSubId) ?? []).Single();
        await updatedOther.IndexId.Should().NotBeEqualTo(otherProfile.IndexId);
    }

    [Test]
    public async Task FailedSubscriptionUpdateDoesNotRunCoreReconciliation()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var completed = await RunUpdateAsync(harness, subscriptionId, (_, _, _) => Task.FromResult(false));

        await completed.Should().BeFalse();
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Core.StopCalls.Should().BeEqualTo(0);
        await harness.Config.IndexId.Should().BeEqualTo(activeProfile.IndexId);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.RunningProfileId.Should().BeEqualTo(activeProfile.IndexId);
    }

    [Test]
    public async Task PartiallySuccessfulBatchRefreshReconcilesRefreshedActiveSubscription()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var activeSubId = NewId("sub");
        var otherSubId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, activeSubId, ActiveContent);
        await SeedSubscriptionAsync(harness, otherSubId, OtherContent, select: false);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var completed = await RunUpdateAsync(harness, string.Empty, async (_, runMutation, token) =>
        {
            var refreshed = await harness.RefreshSubscriptionWithAddBatchAsync(
                activeSubId, ActiveChangedPortContent, runMutation, token);
            return refreshed;
        });

        await completed.Should().BeTrue();
        var refreshedActive = (await ConfigDbQuery.ProfileItems(activeSubId) ?? []).Single();
        await refreshedActive.Port.Should().BeEqualTo(8443);
        await harness.Config.IndexId.Should().BeEqualTo(refreshedActive.IndexId);
        await harness.Core.Launches.Single().Port.Should().BeEqualTo(8443);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.RunningProfileId.Should().BeEqualTo(refreshedActive.IndexId);
    }

    [Test]
    public async Task FullyFailedBatchRefreshDoesNotRunCoreReconciliation()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var completed = await RunUpdateAsync(harness, string.Empty, (_, _, _) => Task.FromResult(false));

        await completed.Should().BeFalse();
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Core.StopCalls.Should().BeEqualTo(0);
        await harness.Config.IndexId.Should().BeEqualTo(activeProfile.IndexId);
        await (await harness.Runtime.GetStatusAsync()).RunningProfileId.Should().BeEqualTo(activeProfile.IndexId);
    }

    [Test]
    public async Task DisabledSubscriptionUpdateIsSkippedWithoutCoreReconciliation()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var activeSubId = NewId("sub");
        var disabledSubId = NewId("sub-disabled");
        var activeProfile = await SeedSubscriptionAsync(harness, activeSubId, ActiveContent);
        await harness.SeedSubscriptionAsync(disabledSubId, enabled: false);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        harness.Runtime.TestHooks!.UpdateSubscriptions = null;
        var task = harness.Runtime.StartSubscriptionUpdateTask(disabledSubId, false, harness.Operations.ShutdownToken);
        await (task is not null).Should().BeTrue();
        await task!.WaitAsync(TimeSpan.FromSeconds(10));

        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Core.StopCalls.Should().BeEqualTo(0);
        await harness.Config.IndexId.Should().BeEqualTo(activeProfile.IndexId);
        await (await harness.Runtime.GetStatusAsync()).RunningProfileId.Should().BeEqualTo(activeProfile.IndexId);
    }

    [Test]
    public async Task StoppedCoreIsNotStartedBySuccessfulSubscriptionRefresh()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        harness.Config.IndexId = oldProfile.IndexId;

        await RunUpdateAsync(harness, subscriptionId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveChangedPortContent, runMutation, token));

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Config.IndexId.Should().BeEqualTo(refreshed.IndexId);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeFalse();
        await status.RuntimeState.Should().BeEqualTo("stopped");
        await status.RunningProfileId.Should().BeNull();
    }

    [Test]
    public async Task FaultedCoreIsNotStartedBySuccessfulSubscriptionRefresh()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.Listening = false;
        var faultedStatus = await harness.Runtime.GetStatusAsync();
        await faultedStatus.CoreRunning.Should().BeFalse();
        await faultedStatus.RuntimeState.Should().BeEqualTo("faulted");
        harness.Core.Listening = true;
        harness.Core.ResetCounters();

        await RunUpdateAsync(harness, subscriptionId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveChangedPortContent, runMutation, token));

        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeFalse();
        await status.RuntimeState.Should().BeEqualTo("faulted");
    }

    [Test]
    public async Task ReconciliationPreflightFailureKeepsExistingCoreRunning()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.ResetCounters();
        harness.Core.PreflightFailure = profile =>
            profile.IndexId == oldProfile.IndexId
                ? null
                : OperationView.Fail("profile_validation_failed", ApiMessageKeys.ProfileInvalid);

        await RunUpdateAsync(harness, subscriptionId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveChangedPortContent, runMutation, token));

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await harness.Core.Running.Should().BeTrue();
        await harness.Core.StopCalls.Should().BeEqualTo(0);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.CurrentProfileId.Should().BeEqualTo(refreshed.IndexId);
        await status.RunningProfileId.Should().BeEqualTo(oldProfile.IndexId);
        await harness.Logs.Recent(200, "Core reconciliation preflight failed").Any().Should().BeTrue();
    }

    [Test]
    public async Task ReconciliationLaunchFailureMarksCoreFaultedAndKeepsError()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.ResetCounters();
        harness.Core.BeforeLaunchAsync = (profile, _) =>
            profile.IndexId == oldProfile.IndexId
                ? Task.CompletedTask
                : throw new InvalidOperationException("launch boom");

        await RunUpdateAsync(harness, subscriptionId,
            (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveChangedPortContent, runMutation, token));

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeFalse();
        await status.RuntimeState.Should().BeEqualTo("faulted");
        await status.CurrentProfileId.Should().BeEqualTo(refreshed.IndexId);
        await status.RunningProfileId.Should().BeEqualTo(refreshed.IndexId);
        await (status.RuntimeFailure ?? string.Empty).Contains("launch boom").Should().BeTrue();
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
        await harness.Logs.Recent(200, "core_start_failed").Any().Should().BeTrue();
    }

    [Test]
    public async Task RefreshCalibrationWaitingForCoreGateDoesNotOverrideCompletedManualSwitch()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        var manualProfile = await harness.SeedProfileAsync(NewId("manual"), remarks: "manual", port: 7443);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var manualInPreflight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseManual = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Core.BeforePreflightAsync = async profile =>
        {
            if (profile.IndexId == manualProfile.IndexId)
            {
                manualInPreflight.TrySetResult();
                await releaseManual.Task;
            }
        };
        var calibrationWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Runtime.TestHooks!.ReconcileWaitingForCoreGate = () => calibrationWaiting.TrySetResult();

        var manualTask = harness.Runtime.SelectProfileAsync(manualProfile.IndexId, CancellationToken.None);
        await manualInPreflight.Task.WaitAsync(TimeSpan.FromSeconds(5));

        harness.Runtime.TestHooks.UpdateSubscriptions = (_, runMutation, token) =>
            harness.RefreshSubscriptionWithAddBatchAsync(subscriptionId, ActiveChangedPortContent, runMutation, token);
        var updateTask = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        await (updateTask is not null).Should().BeTrue();
        await calibrationWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));

        releaseManual.TrySetResult();
        var manualResult = await manualTask.WaitAsync(TimeSpan.FromSeconds(10));
        await manualResult.Success.Should().BeTrue();
        await updateTask!.WaitAsync(TimeSpan.FromSeconds(10));

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await harness.Config.IndexId.Should().BeEqualTo(manualProfile.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
        await harness.Core.Launches.Single().IndexId.Should().BeEqualTo(manualProfile.IndexId);
        await harness.Core.StopCalls.Should().BeEqualTo(1);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.CurrentProfileId.Should().BeEqualTo(manualProfile.IndexId);
        await status.RunningProfileId.Should().BeEqualTo(manualProfile.IndexId);
        await refreshed.IndexId.Should().NotBeEqualTo(activeProfile.IndexId);
    }

    [Test]
    public async Task RefreshCalibrationWaitingForCoreGateDoesNotRestartAfterUserStopsCore()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var stopInProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Core.BeforeStopAsync = async cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            stopInProgress.TrySetResult();
            await releaseStop.Task.WaitAsync(cancellationToken);
        };
        var calibrationWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Runtime.TestHooks!.ReconcileWaitingForCoreGate = () => calibrationWaiting.TrySetResult();

        var stopTask = harness.Runtime.StopCoreAsync(CancellationToken.None);
        await stopInProgress.Task.WaitAsync(TimeSpan.FromSeconds(5));

        harness.Runtime.TestHooks.UpdateSubscriptions = (_, runMutation, token) =>
            harness.RefreshSubscriptionWithAddBatchAsync(subscriptionId, ActiveChangedPortContent, runMutation, token);
        var updateTask = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        await (updateTask is not null).Should().BeTrue();
        await calibrationWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));

        releaseStop.TrySetResult();
        var stopResult = await stopTask.WaitAsync(TimeSpan.FromSeconds(10));
        await stopResult.Success.Should().BeTrue();
        await updateTask!.WaitAsync(TimeSpan.FromSeconds(10));

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await harness.Config.IndexId.Should().BeEqualTo(refreshed.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Core.StopCalls.Should().BeEqualTo(1);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeFalse();
        await status.RuntimeState.Should().BeEqualTo("stopped");
        await status.RunningProfileId.Should().BeNull();
    }

    [Test]
    public async Task ManualStopWaitingBehindCalibrationStillLeavesCoreStopped()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var calibrationInPreflight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCalibration = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Core.BeforePreflightAsync = async profile =>
        {
            if (profile.IndexId != activeProfile.IndexId)
            {
                calibrationInPreflight.TrySetResult();
                await releaseCalibration.Task;
            }
        };
        harness.Runtime.TestHooks!.UpdateSubscriptions = (_, runMutation, token) =>
            harness.RefreshSubscriptionWithAddBatchAsync(subscriptionId, ActiveChangedPortContent, runMutation, token);
        var updateTask = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        await (updateTask is not null).Should().BeTrue();
        await calibrationInPreflight.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stopTask = harness.Runtime.StopCoreAsync(CancellationToken.None);
        releaseCalibration.TrySetResult();
        await updateTask!.WaitAsync(TimeSpan.FromSeconds(10));
        var stopResult = await stopTask.WaitAsync(TimeSpan.FromSeconds(10));

        await stopResult.Success.Should().BeTrue();
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
        await harness.Core.StopCalls.Should().BeEqualTo(2);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeFalse();
        await status.RuntimeState.Should().BeEqualTo("stopped");
        await status.RunningProfileId.Should().BeNull();
    }

    [Test]
    public async Task ConcurrentSubscriptionUpdatesConvergeOnSingleCoreRestart()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var activeSubId = NewId("sub");
        var otherSubId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, activeSubId, ActiveContent);
        await SeedSubscriptionAsync(harness, otherSubId, OtherContent, select: false);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startedCount = 0;
        var updatedOtherContent = "trojan://secret4@127.0.0.4:11443#other-updated";
        harness.Runtime.TestHooks!.UpdateSubscriptions = async (subscriptionIds, runMutation, _) =>
        {
            if (Interlocked.Increment(ref startedCount) == 2)
            {
                bothStarted.TrySetResult();
            }
            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (subscriptionIds.Contains(activeSubId, StringComparer.Ordinal))
            {
                return await harness.RefreshSubscriptionWithAddBatchAsync(
                    activeSubId, ActiveChangedPortContent, runMutation, CancellationToken.None);
            }
            return await harness.RefreshSubscriptionWithAddBatchAsync(
                otherSubId, updatedOtherContent, runMutation, CancellationToken.None);
        };

        var first = harness.Runtime.StartSubscriptionUpdateTask(
            activeSubId, false, harness.Operations.ShutdownToken);
        var second = harness.Runtime.StartSubscriptionUpdateTask(
            otherSubId, false, harness.Operations.ShutdownToken);
        await (first is not null).Should().BeTrue();
        await (second is not null).Should().BeTrue();
        await Task.WhenAll(first!, second!).WaitAsync(TimeSpan.FromSeconds(10));

        var refreshedActive = (await ConfigDbQuery.ProfileItems(activeSubId) ?? []).Single();
        var refreshedOther = (await ConfigDbQuery.ProfileItems(otherSubId) ?? []).Single();
        await refreshedActive.Port.Should().BeEqualTo(8443);
        await refreshedOther.Port.Should().BeEqualTo(11443);
        await harness.Config.IndexId.Should().BeEqualTo(refreshedActive.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.RunningProfileId.Should().BeEqualTo(refreshedActive.IndexId);
    }

    [Test]
    public async Task CommittedRefreshStillPersistsAndReconcilesWhenOperationTokenIsCanceled()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        using var cancellation = new CancellationTokenSource();
        harness.Runtime.TestHooks!.UpdateSubscriptions = async (_, runMutation, token) =>
        {
            var updated = false;
            await runMutation(async () =>
            {
                updated = await ConfigDbHandler.AddBatchServers(
                    ActiveChangedPortContent, subscriptionId, true) > 0;
                cancellation.Cancel();
            }, token);
            return updated;
        };

        var task = harness.Runtime.StartSubscriptionUpdateTask(subscriptionId, false, cancellation.Token);
        await task!.WaitAsync(TimeSpan.FromSeconds(10));

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await refreshed.Port.Should().BeEqualTo(8443);
        await harness.Config.IndexId.Should().BeEqualTo(refreshed.IndexId);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.RunningProfileId.Should().BeEqualTo(refreshed.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
    }

    [Test]
    public async Task CommittedRefreshFinalizesAndReconcilesWhenCanceledBeforeFinalizeWaitsForMutation()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        using var cancellation = new CancellationTokenSource();
        var finalizeReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueFinalize = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Runtime.TestHooks!.UpdateSubscriptions = (_, runMutation, token) =>
            harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveChangedPortContent, runMutation, token);
        harness.Runtime.TestHooks.BeforeSubscriptionFinalize = async () =>
        {
            finalizeReached.TrySetResult();
            await continueFinalize.Task;
        };

        var task = harness.Runtime.StartSubscriptionUpdateTask(subscriptionId, false, cancellation.Token);
        await (task is not null).Should().BeTrue();
        await finalizeReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        continueFinalize.TrySetResult();
        await task!.WaitAsync(TimeSpan.FromSeconds(10));

        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await refreshed.Port.Should().BeEqualTo(8443);
        await harness.Config.IndexId.Should().BeEqualTo(refreshed.IndexId);
        var savedSubscription = await ConfigDbQuery.GetSubItem(subscriptionId);
        await (savedSubscription?.UpdateTime > 0).Should().BeTrue();
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.RunningProfileId.Should().BeEqualTo(refreshed.IndexId);
    }

    [Test]
    public async Task DeletingSubscriptionDuringDownloadDiscardsStaleResult()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var otherSubscriptionId = NewId("other");
        var activeProfile = await SeedSubscriptionAsync(harness, otherSubscriptionId, OtherContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        await using var server = new ControlledSubscriptionServer(ActiveContent);
        var subscriptionId = NewId("sub");
        await harness.SeedSubscriptionAsync(subscriptionId, url: server.Url);

        var task = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        await (task is not null).Should().BeTrue();
        await server.WaitForRequestAsync();

        var deleted = await harness.Runtime.DeleteSubscriptionAsync(subscriptionId);
        await deleted.Success.Should().BeTrue();
        server.Release();
        await task!.WaitAsync(TimeSpan.FromSeconds(10));

        await (await ConfigDbQuery.GetSubItem(subscriptionId)).Should().BeNull();
        await (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Count.Should().BeEqualTo(0);
        await harness.Config.IndexId.Should().BeEqualTo(activeProfile.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Core.StopCalls.Should().BeEqualTo(0);
        await (await harness.Runtime.GetStatusAsync()).RunningProfileId.Should().BeEqualTo(activeProfile.IndexId);
    }

    [Test]
    public async Task UpdatingSubscriptionUrlDuringDownloadDiscardsStaleResult()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        await using var server = new ControlledSubscriptionServer(ActiveContent);
        var subscriptionId = NewId("sub");
        await harness.SeedSubscriptionAsync(subscriptionId, url: server.Url);

        var task = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        await (task is not null).Should().BeTrue();
        await server.WaitForRequestAsync();

        var newUrl = $"http://127.0.0.1:{server.Port}/updated";
        var updated = await harness.Runtime.UpdateSubscriptionAsync(
            subscriptionId, new SubscriptionInput("updated-sub", newUrl, Enabled: true));
        await updated.Success.Should().BeTrue();
        server.Release();
        await task!.WaitAsync(TimeSpan.FromSeconds(10));

        var savedSubscription = await ConfigDbQuery.GetSubItem(subscriptionId);
        await savedSubscription!.Url.Should().BeEqualTo(newUrl);
        await (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task DisablingSubscriptionDuringDownloadDiscardsStaleResult()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        await using var server = new ControlledSubscriptionServer(ActiveContent);
        var subscriptionId = NewId("sub");
        await harness.SeedSubscriptionAsync(subscriptionId, url: server.Url);

        var task = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        await (task is not null).Should().BeTrue();
        await server.WaitForRequestAsync();

        var updated = await harness.Runtime.UpdateSubscriptionAsync(
            subscriptionId, new SubscriptionInput("disabled-sub", server.Url, Enabled: false));
        await updated.Success.Should().BeTrue();
        server.Release();
        await task!.WaitAsync(TimeSpan.FromSeconds(10));

        var savedSubscription = await ConfigDbQuery.GetSubItem(subscriptionId);
        await savedSubscription!.Enabled.Should().BeFalse();
        await (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task ShutdownDuringSubscriptionUpdateDrainsWithoutDeadlock()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var updateStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Runtime.TestHooks!.UpdateSubscriptions = async (_, _, cancellationToken) =>
        {
            updateStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return true;
        };
        var task = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        await (task is not null).Should().BeTrue();
        await updateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var drained = await harness.Operations.StopAndDrainAsync(
            CancellationToken.None, TimeSpan.FromSeconds(3));
        await drained.Should().BeTrue();
        await task!.WaitAsync(TimeSpan.FromSeconds(3));
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
    }

    [Test]
    public async Task ShutdownDuringCalibrationCancelsCleanlyAndReleasesCoreGate()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(activeProfile.IndexId);
        harness.Core.ResetCounters();

        var calibrationInPreflight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Core.BeforePreflightAsync = async profile =>
        {
            if (profile.IndexId != activeProfile.IndexId)
            {
                calibrationInPreflight.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, harness.Operations.ShutdownToken);
            }
        };
        harness.Runtime.TestHooks!.UpdateSubscriptions = (_, runMutation, token) =>
            harness.RefreshSubscriptionWithAddBatchAsync(
                subscriptionId, ActiveChangedPortContent, runMutation, token);
        var task = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        await (task is not null).Should().BeTrue();
        await calibrationInPreflight.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var drained = await harness.Operations.StopAndDrainAsync(
            CancellationToken.None, TimeSpan.FromSeconds(3));
        await drained.Should().BeTrue();
        await task!.WaitAsync(TimeSpan.FromSeconds(3));
        await harness.Core.LaunchAttempts.Should().BeEqualTo(0);
        await harness.Logs.Recent(200, "canceled during shutdown").Any().Should().BeTrue();

        // The Core gate must have been released even though calibration was canceled.
        var stopResult = await harness.Runtime.StopCoreAsync(CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(3));
        await stopResult.Success.Should().BeTrue();
    }

    [Test]
    public async Task SubscriptionImportReplacesActiveNodeAndReconcilesWithinExistingOperationLease()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var oldProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        await harness.StartFakeCoreOnAsync(oldProfile.IndexId);
        harness.Core.ResetCounters();

        await using var requestLease = await harness.Operations.EnterOperationAsync();
        var result = await harness.Runtime.ImportProfilesAsync(
            new ProfileImportRequest(ActiveChangedPortContent, subscriptionId, IsSubscription: true),
            requestLease.Token).WaitAsync(TimeSpan.FromSeconds(10));

        await result.Success.Should().BeTrue();
        var refreshed = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        await refreshed.IndexId.Should().NotBeEqualTo(oldProfile.IndexId);
        await refreshed.Port.Should().BeEqualTo(8443);
        await harness.Config.IndexId.Should().BeEqualTo(refreshed.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(1);
        await harness.Core.StopCalls.Should().BeEqualTo(1);
        await harness.Core.Launches.Single().Port.Should().BeEqualTo(8443);
        var status = await harness.Runtime.GetStatusAsync();
        await status.CoreRunning.Should().BeTrue();
        await status.CurrentProfileId.Should().BeEqualTo(refreshed.IndexId);
        await status.RunningProfileId.Should().BeEqualTo(refreshed.IndexId);
    }

    [Test]
    public async Task ManualCoreOperationsAndSubscriptionManagementRemainFunctional()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var subscriptionId = NewId("sub");
        var activeProfile = await SeedSubscriptionAsync(harness, subscriptionId, ActiveContent);
        harness.Core.ResetCounters();

        var started = await harness.Runtime.StartCoreAsync(null, CancellationToken.None);
        await started.Success.Should().BeTrue();
        var runningStatus = await harness.Runtime.GetStatusAsync();
        await runningStatus.CoreRunning.Should().BeTrue();
        await runningStatus.RunningProfileId.Should().BeEqualTo(activeProfile.IndexId);

        var restarted = await harness.Runtime.RestartCoreAsync(CancellationToken.None);
        await restarted.Success.Should().BeTrue();
        var restartedStatus = await harness.Runtime.GetStatusAsync();
        await restartedStatus.CoreRunning.Should().BeTrue();
        await restartedStatus.RunningProfileId.Should().BeEqualTo(activeProfile.IndexId);
        await harness.Core.LaunchAttempts.Should().BeEqualTo(2);

        var stopped = await harness.Runtime.StopCoreAsync(CancellationToken.None);
        await stopped.Success.Should().BeTrue();
        var stoppedStatus = await harness.Runtime.GetStatusAsync();
        await stoppedStatus.CoreRunning.Should().BeFalse();
        await stoppedStatus.RuntimeState.Should().BeEqualTo("stopped");

        var subscriptions = await harness.Runtime.GetSubscriptionsAsync();
        await subscriptions.Any(item => item.Id == subscriptionId).Should().BeTrue();
        var profiles = await harness.Runtime.GetProfilesAsync(subscriptionId, null);
        await profiles.Any(item => item.IndexId == activeProfile.IndexId && item.IsCurrent).Should().BeTrue();
    }

    [Test]
    public async Task SubscriptionRefreshMigratesStatisticsAndKeepsProfileOrderingSupport()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        await ProfileExManager.Instance.ClearAll();
        harness.Config.GuiItem.EnableStatistics = true;
        try
        {
            var subscriptionId = NewId("sub");
            await harness.SeedSubscriptionAsync(subscriptionId);
            var content = "trojan://secret@127.0.0.1:443#active\ntrojan://secret2@127.0.0.2:9443#other";
            await ConfigDbHandler.AddBatchServers(content, subscriptionId, true);
            var oldProfiles = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? [])
                .OrderBy(p => ProfileExManager.Instance.GetSort(p.IndexId))
                .ToList();
            await oldProfiles.Count.Should().BeEqualTo(2);
            var initialMove = await ConfigDbHandler.MoveServer(
                oldProfiles.Select(p => p.IndexId).ToList(), 0, EMove.Top);
            await initialMove.Should().BeEqualTo(0);

            await SQLiteHelper.Instance.ReplaceAsync(new ServerStatItem
            {
                IndexId = oldProfiles[0].IndexId,
                TotalUp = 1234,
                TotalDown = 5678,
                TodayUp = 12,
                TodayDown = 34,
                DateNow = DateTime.Now.Date.Ticks,
            });
            await StatisticsManager.Instance.Init(harness.Config, _ => Task.CompletedTask);

            await RunUpdateAsync(harness, subscriptionId,
                (_, runMutation, token) => harness.RefreshSubscriptionWithAddBatchAsync(
                    subscriptionId, content, runMutation, token));

            var refreshedProfiles = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? [])
                .OrderBy(p => ProfileExManager.Instance.GetSort(p.IndexId))
                .ToList();
            await refreshedProfiles.Count.Should().BeEqualTo(2);
            await refreshedProfiles[0].Remarks.Should().BeEqualTo("active");
            await refreshedProfiles[1].Remarks.Should().BeEqualTo("other");
            var refreshedSorts = refreshedProfiles
                .Select(p => ProfileExManager.Instance.GetSort(p.IndexId))
                .ToList();
            await (refreshedSorts[0] < refreshedSorts[1]).Should().BeTrue();

            var stats = await SQLiteHelper.Instance.TableAsync<ServerStatItem>().ToListAsync();
            var migrated = stats.SingleOrDefault(s => s.IndexId == refreshedProfiles[0].IndexId);
            await migrated.Should().NotBeNull();
            await migrated!.TotalUp.Should().BeEqualTo(1234);
            await migrated.TotalDown.Should().BeEqualTo(5678);
            await migrated.TodayUp.Should().BeEqualTo(12);
            await migrated.TodayDown.Should().BeEqualTo(34);

            var moveResult = await ConfigDbHandler.MoveServer(
                refreshedProfiles.Select(p => p.IndexId).ToList(), 1, EMove.Top);
            await moveResult.Should().BeEqualTo(0);
            await (ProfileExManager.Instance.GetSort(refreshedProfiles[1].IndexId)
                < ProfileExManager.Instance.GetSort(refreshedProfiles[0].IndexId)).Should().BeTrue();
        }
        finally
        {
            StatisticsManager.Instance.Close();
            await StatisticsManager.Instance.ClearAllServerStatistics();
        }
    }

    private static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private static async Task<ProfileItem> SeedSubscriptionAsync(
        RuntimeConsistencyTestHarness harness,
        string subscriptionId,
        string content,
        bool select = true)
    {
        await harness.SeedSubscriptionAsync(subscriptionId);
        var count = await ConfigDbHandler.AddBatchServers(content, subscriptionId, true);
        if (count <= 0)
        {
            throw new InvalidOperationException("Could not seed subscription profiles.");
        }
        var profile = (await ConfigDbQuery.ProfileItems(subscriptionId) ?? []).Single();
        if (select)
        {
            harness.Config.IndexId = profile.IndexId;
        }
        return profile;
    }

    private static async Task<bool> RunUpdateAsync(
        RuntimeConsistencyTestHarness harness,
        string subscriptionId,
        SubscriptionUpdateSimulator simulator)
    {
        var result = false;
        harness.Runtime.TestHooks!.UpdateSubscriptions = async (subscriptionIds, runMutation, cancellationToken) =>
        {
            result = await simulator(subscriptionIds, runMutation, cancellationToken);
            return result;
        };
        var task = harness.Runtime.StartSubscriptionUpdateTask(
            subscriptionId, false, harness.Operations.ShutdownToken);
        if (task is null)
        {
            return false;
        }
        await task.WaitAsync(TimeSpan.FromSeconds(10));
        return result;
    }

    private sealed class ControlledSubscriptionServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource _requestReceived =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _serveTask;
        private readonly string _content;

        public ControlledSubscriptionServer(string content)
        {
            _content = content;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = $"http://127.0.0.1:{Port}/subscription";
            _serveTask = Task.Run(ServeAsync);
        }

        public int Port { get; }
        public string Url { get; }

        public Task WaitForRequestAsync() => _requestReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public void Release() => _release.TrySetResult();

        private async Task ServeAsync()
        {
            using var client = await _listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
            {
            }
            _requestReceived.TrySetResult();
            await _release.Task;
            var body = Encoding.UTF8.GetBytes(_content);
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header);
            await stream.WriteAsync(body);
            await stream.FlushAsync();
        }

        public async ValueTask DisposeAsync()
        {
            _release.TrySetResult();
            _listener.Stop();
            try
            {
                await _serveTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // Best-effort cleanup for the test server.
            }
        }
    }
}
