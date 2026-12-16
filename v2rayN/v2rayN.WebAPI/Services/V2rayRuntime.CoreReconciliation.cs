using ServiceLib.Handler.Builder;
using v2rayN.WebAPI.Contracts;

namespace v2rayN.WebAPI.Services;

internal enum CoreReconciliationOutcome
{
    SkippedCoreNotRunning,
    AlreadyConsistent,
    Restarted,
    StoppedNoReplacement,
    PreflightFailed,
    StartFailed,
    StopFailed,
    Failed,
}

internal sealed record CoreReconciliationResult(
    CoreReconciliationOutcome Outcome,
    OperationView? CoreOperation = null);

public sealed partial class V2rayRuntime
{
    private async Task ReconcileCoreRuntimeAfterCommittedChangeAsync(string trigger)
    {
        if (_operations.IsStopping)
        {
            AddLog("core", $"Core reconciliation skipped after {trigger}: service is stopping.");
            return;
        }

        try
        {
            await using var operation = await _operations.EnterOperationAsync(_operations.ShutdownToken);
            await ReconcileCoreRuntimeWithinOperationAsync(trigger, operation.Token);
        }
        catch (OperationCanceledException) when (_operations.IsStopping)
        {
            AddLog("core", $"Core reconciliation canceled during shutdown after {trigger}.");
        }
        catch (OperationCanceledException)
        {
            AddLog("core", $"Core reconciliation canceled after {trigger}.");
        }
        catch (Exception exception)
        {
            AddLog("core", $"Core reconciliation failed after {trigger}: {exception.Message}");
        }
    }

    private async Task ReconcileCoreRuntimeWithinOperationAsync(string trigger, CancellationToken cancellationToken)
    {
        try
        {
            await ReconcileCoreRuntimeAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (_operations.IsStopping || cancellationToken.IsCancellationRequested)
        {
            AddLog("core", $"Core reconciliation canceled during shutdown after {trigger}.");
        }
        catch (Exception exception)
        {
            AddLog("core", $"Core reconciliation failed after {trigger}: {exception.Message}");
        }
    }

    private async Task<CoreReconciliationResult> ReconcileCoreRuntimeAsync(CancellationToken cancellationToken)
    {
        const int maxAttempts = 8;
        var defaultResolutionAttempted = false;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TestHooks?.ReconcileWaitingForCoreGate?.Invoke();
            await _coreGate.WaitAsync(cancellationToken);
            var resolveDefault = false;
            var waitForMutation = false;
            try
            {
                var snapshot = CurrentCoreRuntime;
                if (snapshot.State != CoreRuntimeState.Running || !HasTrackedCoreProcesses)
                {
                    AddLog("core", $"Core reconciliation skipped because the Core is not running ({snapshot.State.ToString().ToLowerInvariant()}).");
                    return new CoreReconciliationResult(CoreReconciliationOutcome.SkippedCoreNotRunning);
                }

                var version = _mutations.Version;
                var selectedProfileId = Config.IndexId ?? string.Empty;
                var selectedProfile = selectedProfileId.IsNullOrEmpty()
                    ? null
                    : await ConfigDbQuery.GetProfileItem(selectedProfileId);
                if (IsMutationStale(version))
                {
                    waitForMutation = true;
                }
                else if (selectedProfile is null)
                {
                    if (!defaultResolutionAttempted)
                    {
                        resolveDefault = true;
                    }
                    else
                    {
                        AddLog("core", "Core reconciliation is stopping the Core because the selected profile was removed and no valid replacement profile exists.");
                        var stop = await StopCoreLockedAsync(cancellationToken);
                        return stop.Success
                            ? new CoreReconciliationResult(CoreReconciliationOutcome.StoppedNoReplacement, stop)
                            : new CoreReconciliationResult(CoreReconciliationOutcome.StopFailed, stop);
                    }
                }
                else if (string.Equals(snapshot.ProfileId, selectedProfile.IndexId, StringComparison.Ordinal))
                {
                    AddLog("core", "Core reconciliation confirmed the running Core already matches the selected profile.");
                    return new CoreReconciliationResult(CoreReconciliationOutcome.AlreadyConsistent);
                }
                else
                {
                    var preflight = await BuildAndValidateCoreLaunchAsync(selectedProfile);
                    if (IsMutationStale(version))
                    {
                        waitForMutation = true;
                    }
                    else if (preflight.Failure is { } preflightFailure)
                    {
                        AddLog("core", $"Core reconciliation preflight failed ({preflightFailure.Code}).");
                        return new CoreReconciliationResult(CoreReconciliationOutcome.PreflightFailed, preflightFailure);
                    }
                    else if (!string.Equals(Config.IndexId, selectedProfile.IndexId, StringComparison.Ordinal)
                             || CurrentCoreRuntime.State != CoreRuntimeState.Running
                             || !HasTrackedCoreProcesses
                             || !string.Equals(CurrentCoreRuntime.ProfileId, snapshot.ProfileId, StringComparison.Ordinal))
                    {
                        waitForMutation = true;
                    }
                    else
                    {
                        var launch = await LaunchPreflightedCoreLockedAsync(preflight, cancellationToken);
                        if (launch.Success)
                        {
                            AddLog("core", "Core reconciliation restarted the Core with the refreshed selected profile.");
                            return new CoreReconciliationResult(CoreReconciliationOutcome.Restarted, launch);
                        }

                        AddLog("core", $"Core reconciliation failed to restart the Core ({launch.Code}).");
                        return new CoreReconciliationResult(CoreReconciliationOutcome.StartFailed, launch);
                    }
                }
            }
            finally
            {
                _coreGate.Release();
            }

            if (resolveDefault)
            {
                defaultResolutionAttempted = true;
                await ResolveDefaultCoreSelectionAsync(cancellationToken);
                continue;
            }

            if (waitForMutation)
            {
                if (attempt + 1 >= maxAttempts)
                {
                    break;
                }
                await _mutations.RunAsync(static () => Task.CompletedTask, cancellationToken);
                continue;
            }
        }

        AddLog("core", "Core reconciliation did not converge because configuration kept changing.");
        return new CoreReconciliationResult(CoreReconciliationOutcome.Failed);
    }

    private async Task ResolveDefaultCoreSelectionAsync(CancellationToken cancellationToken)
    {
        await _mutations.RunAsync(async () =>
        {
            if (await ConfigDbQuery.GetProfileItem(Config.IndexId) is not null)
            {
                return;
            }

            var fallback = await ConfigTextHandler.GetDefaultServer();
            if (fallback is null || !fallback.IsValid())
            {
                var validFallback = (await ConfigDbQuery.ProfileItems(string.Empty) ?? [])
                    .FirstOrDefault(item => item.IsValid());
                if (validFallback is not null)
                {
                    if (await ConfigTextHandler.SetDefaultServerIndex(validFallback.IndexId) != 0)
                    {
                        throw new IOException("ServiceLib could not select a replacement profile.");
                    }
                }
                else
                {
                    Config.IndexId = string.Empty;
                    Config.PreIndexId = string.Empty;
                }
            }

            await EnsureConfigSaveSucceededAsync(() => ConfigTextHandler.SaveConfig());
        }, cancellationToken);
    }
}
