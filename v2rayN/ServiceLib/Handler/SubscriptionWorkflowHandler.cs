namespace ServiceLib.Handler;

public class SubscriptionWorkflowHandler(Config config, Func<bool, string, Task> updateFunc)
{
    public async Task<bool> RunAsync(SubscriptionWorkflowItem options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.SubIds);
        if (options.SubIds.Count == 0 || options.SubIds.Any(id => id.IsNullOrEmpty()))
        {
            throw new ArgumentException("At least one nonempty subscription ID is required.", nameof(options));
        }

        var subIds = options.SubIds.Distinct().ToList();
        var autoTest = options.AutoTestAfterUpdateSubscription;
        var autoRemove = options.AutoRemoveInvalidAfterTest;
        var autoSort = options.AutoSortAfterTest;
        var subscriptionHandler = new SubscriptionHandler(config, options.UseProxy, updateFunc);
        var updatedSubIds = new List<string>();
        var success = true;

        foreach (var subId in subIds)
        {
            if (await subscriptionHandler.UpdateProcess(subId))
            {
                updatedSubIds.Add(subId);
            }
            else
            {
                success = false;
            }
        }

        if ((!autoTest && !autoRemove && !autoSort) || updatedSubIds.Count == 0)
        {
            return success;
        }

        foreach (var subId in updatedSubIds)
        {
            var profiles = await ConfigDbQuery.ProfileItems(subId)
                ?? throw new InvalidOperationException($"Could not query profiles for subscription '{subId}'.");
            if (autoTest)
            {
                if (profiles.Count == 0)
                {
                    throw new InvalidOperationException($"Subscription '{subId}' has no profiles after updating.");
                }
                var speedtestService = new SpeedtestService(config, _ => Task.CompletedTask);
                await speedtestService.RunLoop(ESpeedActionType.Realping, profiles);
            }

            if (autoRemove && profiles.Any(profile => !profile.ConfigType.IsComplexType()))
            {
                var removed = await ConfigDbHandler.RemoveInvalidServerResult(subId);
                if (removed < 0)
                {
                    throw new InvalidOperationException($"Could not remove invalid profiles for subscription '{subId}'.");
                }
                await updateFunc(false, string.Format(ResUI.RemoveInvalidServerResultTip, removed));
            }

            if (autoSort)
            {
                var remainingProfiles = await ConfigDbQuery.ProfileItems(subId)
                    ?? throw new InvalidOperationException($"Could not query profiles for subscription '{subId}'.");
                if (remainingProfiles.Count > 0
                    && await ConfigDbHandler.SortServers(subId, nameof(EServerColName.DelayVal), true) != 0)
                {
                    throw new InvalidOperationException($"Could not sort profiles for subscription '{subId}'.");
                }
                await ProfileExManager.Instance.SaveTo();
            }
        }

        return success;
    }
}
