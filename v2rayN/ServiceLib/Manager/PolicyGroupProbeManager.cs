namespace ServiceLib.Manager;

/// <summary>
/// Probes the active policy group's members with the same real-connection test used by the
/// context menu. Demotion needs no extra state: a member whose recorded delay is -1 is simply
/// left out the next time a config is generated.
/// </summary>
public sealed class PolicyGroupProbeManager
{
    private static readonly string _tag = "PolicyGroupProbeManager";
    private static readonly Lazy<PolicyGroupProbeManager> _instance = new(() => new());
    public static PolicyGroupProbeManager Instance => _instance.Value;

    public static readonly EventChannel<SpeedTestResult> DelayUpdated = new();

    private int _running;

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

            var service = new SpeedtestService(config, result =>
            {
                // Progress messages share this callback; only real delay values are published.
                if (int.TryParse(result.Delay, out _))
                {
                    DelayUpdated.Publish(result);
                }
                return Task.CompletedTask;
            });
            await service.RunLoop(ESpeedActionType.Realping, members);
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
