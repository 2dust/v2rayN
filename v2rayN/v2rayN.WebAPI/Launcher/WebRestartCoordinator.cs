using System.ComponentModel;
using System.Diagnostics;
using v2rayN.WebAPI.Configuration;

namespace v2rayN.WebAPI.Launcher;

public enum WebLifecycleAction
{
    Stop,
    Restart,
    RestoreAndRestart,
    Shutdown,
}

public enum WebLifecycleOwner
{
    None,
    ExternalSupervisor,
    NativeProcess,
}

public sealed record WebLifecyclePlan(WebLifecycleAction Action, WebLifecycleOwner Owner)
{
    public bool ShouldStartReplacement => Owner == WebLifecycleOwner.NativeProcess
        && Action is WebLifecycleAction.Restart or WebLifecycleAction.RestoreAndRestart;

    public bool ExitsForSupervisor => Owner == WebLifecycleOwner.ExternalSupervisor
        && Action is WebLifecycleAction.Restart or WebLifecycleAction.RestoreAndRestart;
}

public static class WebLifecyclePlanner
{
    public static WebLifecyclePlan Create(
        WebLifecycleAction action,
        bool supportsNativeRestart,
        bool daemonEnvironment,
        bool containerEnvironment)
    {
        var owner = action is not (WebLifecycleAction.Restart or WebLifecycleAction.RestoreAndRestart)
            ? WebLifecycleOwner.None
            : daemonEnvironment || containerEnvironment
                ? WebLifecycleOwner.ExternalSupervisor
                : supportsNativeRestart
                    ? WebLifecycleOwner.NativeProcess
                    : WebLifecycleOwner.None;
        return new WebLifecyclePlan(action, owner);
    }
}

public sealed record WebReplacementCommand(
    string LauncherPath,
    string[] Arguments,
    string WorkingDirectory,
    bool CreateNoWindow = false)
{
    public ProcessStartInfo ToProcessStartInfo()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = LauncherPath,
            WorkingDirectory = WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = CreateNoWindow,
        };
        foreach (var argument in Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        return startInfo;
    }

    public static string? GetManagedEntryPoint(string? processPath, IReadOnlyList<string> commandLine) =>
        !string.IsNullOrWhiteSpace(processPath)
        && Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
        && commandLine.Count > 0
        && commandLine[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? commandLine[0]
            : null;

    public static WebReplacementCommand? Create(
        string? setsidPath,
        string? processPath,
        string? managedEntryPoint,
        IEnumerable<string> hostArguments) =>
        CreateNative(
            isLinux: true,
            isWindows: false,
            setsidPath,
            processPath,
            managedEntryPoint,
            hostArguments);

    public static WebReplacementCommand? CreateNative(
        bool isLinux,
        bool isWindows,
        string? setsidPath,
        string? processPath,
        string? managedEntryPoint,
        IEnumerable<string> hostArguments)
    {
        if ((!isLinux && !isWindows)
            || string.IsNullOrWhiteSpace(processPath)
            || (isLinux && string.IsNullOrWhiteSpace(setsidPath)))
        {
            return null;
        }

        var arguments = new List<string>();
        var launcherPath = isLinux ? setsidPath! : processPath;
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(managedEntryPoint)
                || !managedEntryPoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (isLinux)
            {
                arguments.Add(Path.GetFullPath(processPath));
            }
            arguments.Add(Path.GetFullPath(managedEntryPoint));
        }
        else if (isLinux)
        {
            arguments.Add(Path.GetFullPath(processPath));
        }

        arguments.Add(WebLaunchOptions.BackgroundChildFlag);
        arguments.AddRange(hostArguments);
        return new WebReplacementCommand(
            Path.GetFullPath(launcherPath),
            arguments.ToArray(),
            Environment.CurrentDirectory,
            CreateNoWindow: isWindows);
    }
}

public interface IWebReplacementProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }

    void KillTree();
}

public interface IWebReplacementProcessStarter
{
    IWebReplacementProcess? Start(WebReplacementCommand command);
}

public interface IWebInstanceOwnershipProbe
{
    bool IsLockHeld(string lockPath);

    int? ReadOwnerProcessId(string lockPath);
}

public sealed class FileWebInstanceOwnershipProbe : IWebInstanceOwnershipProbe
{
    public bool IsLockHeld(string lockPath) => File.Exists(lockPath) && WebInstanceLock.IsHeld(lockPath);

    public int? ReadOwnerProcessId(string lockPath) => WebInstanceLock.ReadOwnerProcessId(lockPath);
}

public sealed class NativeReplacementProcessStarter : IWebReplacementProcessStarter
{
    public IWebReplacementProcess? Start(WebReplacementCommand command)
    {
        try
        {
            var process = Process.Start(command.ToProcessStartInfo());
            return process is null ? null : new ReplacementProcess(process);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or Win32Exception)
        {
            throw new InvalidOperationException(
                $"Could not start '{command.LauncherPath}' for the native Web replacement: {exception.Message}",
                exception);
        }
    }

    private sealed class ReplacementProcess(Process process) : IWebReplacementProcess
    {
        public int Id => process.Id;

        public bool HasExited
        {
            get
            {
                try
                { return process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }

        public void KillTree()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                // A process may exit between the check and the kill request.
            }
        }

        public void Dispose() => process.Dispose();
    }
}

public sealed record WebRestartHandoffResult(bool Success, string Message, int? ReplacementProcessId = null);

public sealed class NativeWebRestartCoordinator
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(200);

    private readonly IWebHealthProbe _healthProbe;
    private readonly IWebReplacementProcessStarter _processStarter;
    private readonly IWebInstanceOwnershipProbe _ownershipProbe;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _pollInterval;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeProvider _timeProvider;

    public NativeWebRestartCoordinator(
        IWebHealthProbe healthProbe,
        IWebReplacementProcessStarter processStarter,
        IWebInstanceOwnershipProbe ownershipProbe,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeProvider? timeProvider = null)
    {
        _healthProbe = healthProbe;
        _processStarter = processStarter;
        _ownershipProbe = ownershipProbe;
        _timeout = timeout ?? CoreStartupBudget.OwnerRelease;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _delay = delay ?? ((duration, token) => Task.Delay(duration, _timeProvider, token));
        if (_timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        if (_pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        }
    }

    public async Task<WebRestartHandoffResult> StartReplacementAfterOwnerReleaseAsync(
        string lockPath,
        Uri healthUri,
        WebReplacementCommand command,
        CancellationToken cancellationToken = default,
        bool? expectedCoreRunning = null)
    {
        var started = _timeProvider.GetTimestamp();
        while (_ownershipProbe.IsLockHeld(lockPath))
        {
            var remaining = Min(_timeout, CoreStartupBudget.OwnerRelease) - _timeProvider.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
            {
                return new(false, "The previous Web owner did not release the current data-scope instance lock.");
            }
            await _delay(Min(_pollInterval, remaining), cancellationToken);
        }

        // Preserve the original shared 35s deadline by default. With an extended
        // budget, lock contention must not consume the replacement's startup time.
        if (_timeout > CoreStartupBudget.OwnerRelease)
        {
            started = _timeProvider.GetTimestamp();
        }

        IWebReplacementProcess? replacement;
        try
        {
            replacement = _processStarter.Start(command);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or Win32Exception)
        {
            return new(false, $"The native replacement process could not be started: {exception.Message}");
        }
        if (replacement is null)
        {
            return new(false, "The native replacement process could not be started.");
        }

        using (replacement)
        {
            while (_timeProvider.GetElapsedTime(started) < _timeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_ownershipProbe.IsLockHeld(lockPath))
                {
                    var ownerProcessId = _ownershipProbe.ReadOwnerProcessId(lockPath);
                    if (ownerProcessId == replacement.Id)
                    {
                        var health = await _healthProbe.ProbeAsync(healthUri, cancellationToken);
                        if (health.IsHealthy && health.InstanceProcessId == replacement.Id)
                        {
                            if (expectedCoreRunning is bool wasRunning && !CoreIntentMatches(health, wasRunning))
                            {
                                return new(false,
                                    $"The native replacement Web instance is healthy, but the previous Core {(wasRunning ? "running" : "stopped")} intent was not restored.",
                                    replacement.Id);
                            }
                            return new(true, "The native replacement Web instance is healthy.", replacement.Id);
                        }
                    }
                }

                if (replacement.HasExited)
                {
                    return new(false, "The native replacement process exited before its Web health endpoint became ready.", replacement.Id);
                }

                var remaining = _timeout - _timeProvider.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }
                await _delay(Min(_pollInterval, remaining), cancellationToken);
            }

            var currentOwner = _ownershipProbe.IsLockHeld(lockPath)
                ? _ownershipProbe.ReadOwnerProcessId(lockPath)
                : null;
            if (!replacement.HasExited && (!currentOwner.HasValue || currentOwner == replacement.Id))
            {
                replacement.KillTree();
            }
            return new(false, "The native replacement Web instance did not become healthy before the startup timeout.", replacement.Id);
        }
    }

    private static bool CoreIntentMatches(WebHealthProbeResult health, bool expectedRunning)
    {
        if (!string.Equals(health.CoreState, expectedRunning ? "running" : "stopped", StringComparison.Ordinal))
        {
            return false;
        }

        return expectedRunning
            ? health.CoreProcessIds is { Count: > 0 }
            : health.CoreProcessIds is { Count: 0 };
    }

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;
}
