namespace ServiceLib.Manager;

/// <summary>
/// Probes the members of the active policy group with the same real-connection test used by the
/// context menu, publishes the result to the profile delay column, and demotes members that keep
/// failing. Demoted members are left out the next time a core configuration is generated.
/// </summary>
public sealed class PolicyGroupProbeManager
{
    private static readonly string _tag = "PolicyGroupProbeManager";
    private static readonly Lazy<PolicyGroupProbeManager> _instance = new(() => new());
    public static PolicyGroupProbeManager Instance => _instance.Value;

    public static readonly EventChannel<SpeedTestResult> DelayUpdated = new();

    private sealed class ProbeState
    {
        public int Failures;
        public bool Degraded;
    }

    private readonly ConcurrentDictionary<string, ProbeState> _states = new();
    private int _running;

    public bool IsDegraded(string? indexId)
    {
        return indexId.IsNotEmpty() && _states.TryGetValue(indexId, out var state) && state.Degraded;
    }

    public int DegradedCount => _states.Count(t => t.Value.Degraded);

    /// <summary>
    /// Subscription updates can bring back a node that was previously unreachable, so every
    /// demotion is cleared and a fresh probe is scheduled shortly after the update finishes.
    /// </summary>
    public void ResetDegradedAndScheduleProbe(Config config)
    {
        ResetDegraded();
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            await RunAsync(config);
        });
    }

    public void ResetDegraded()
    {
        foreach (var state in _states.Values)
        {
            state.Failures = 0;
            state.Degraded = false;
        }
    }

    /// <summary>
    /// Keeps at least one member so that a group can never become empty because of demotions.
    /// </summary>
    public List<ProfileItem> FilterDegraded(List<ProfileItem> nodes)
    {
        if (nodes.Count <= 1)
        {
            return nodes;
        }
        var kept = nodes.Where(t => !IsDegraded(t.IndexId)).ToList();
        return kept.Count > 0 ? kept : nodes;
    }

    public async Task RunAsync(Config config)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        try
        {
            if (config.IndexId.IsNullOrEmpty())
            {
                return;
            }

            var active = await ConfigDbQuery.GetProfileItem(config.IndexId);
            if (active is null || active.ConfigType != EConfigType.PolicyGroup)
            {
                return;
            }

            var (members, _) = await GroupProfileManager.GetChildProfileItems(active);
            members = members.Where(t => t.IndexId.IsNotEmpty() && !t.ConfigType.IsGroupType()).ToList();
            if (members.Count <= 0)
            {
                return;
            }

            var results = new ConcurrentDictionary<string, int>();
            var service = new SpeedtestService(config, result =>
            {
                // Progress messages such as "testing..." share the same callback, so only
                // numeric results are treated as a probe outcome.
                if (result.IndexId.IsNotEmpty() && int.TryParse(result.Delay, out var delay))
                {
                    results[result.IndexId] = delay;
                    DelayUpdated.Publish(result);
                }
                return Task.CompletedTask;
            });

            await service.RunLoop(ESpeedActionType.Realping, members);

            foreach (var (indexId, delay) in results)
            {
                var state = _states.GetOrAdd(indexId, _ => new ProbeState());
                if (delay > 0)
                {
                    state.Failures = 0;
                    state.Degraded = false;
                    continue;
                }

                state.Failures++;
                if (state.Failures < Global.PolicyGroupDegradeFailureCount)
                {
                    continue;
                }

                if (!state.Degraded)
                {
                    Logging.SaveLog($"{_tag}: '{indexId}' demoted after {state.Failures} consecutive failures.");
                }
                state.Degraded = true;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }
}
