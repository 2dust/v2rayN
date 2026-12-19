using v2rayN.WebAPI.Contracts;

namespace v2rayN.WebAPI.Services;

internal delegate Task<bool> SubscriptionUpdateSimulator(
    IReadOnlyList<string> subscriptionIds,
    Func<Func<Task>, CancellationToken, Task> runMutation,
    CancellationToken cancellationToken);

internal sealed class RuntimeTestHooks
{
    public SubscriptionUpdateSimulator? UpdateSubscriptions { get; set; }
    public Func<ProfileItem, Task<CoreLaunchPreflightResult>>? BuildPreflight { get; set; }
    public Func<ProfileItem, CancellationToken, Task>? LaunchCoreProcess { get; set; }
    public Func<CancellationToken, Task>? StopCore { get; set; }
    public TimeProvider? ListenerClock { get; set; }
    public Func<TimeSpan, CancellationToken, Task>? ListenerDelay { get; set; }
    public Func<int, CancellationToken, Task<bool>>? IsListening { get; set; }
    public Func<CoreProcessIdentity[]>? ActiveCoreProcesses { get; set; }
    public Action? ReconcileWaitingForCoreGate { get; set; }
    public Func<Task>? BeforeSubscriptionFinalize { get; set; }
    public bool SuppressCoreMonitor { get; set; }
}
