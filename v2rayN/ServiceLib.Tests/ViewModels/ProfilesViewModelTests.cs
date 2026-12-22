using ReactiveUI.Builder;
using ReactiveUI.Primitives;
using ServiceLib.Tests.CoreConfig;
using ServiceLib.ViewModels;

namespace ServiceLib.Tests.ViewModels;

[NotInParallel]
public class ProfilesViewModelTests
{
    static ProfilesViewModelTests()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
    }

    [Test]
    [Arguments("failed", 1)]
    [Arguments("working", 0)]
    public async Task RemoveInvalidServerResult_ShouldReloadOnlyWhenTheActiveServerWasRemoved(string active, int expectedReloads)
    {
        TestDatabase.Initialize();
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        await ProfileExManager.Instance.Init();

        var prefix = Guid.NewGuid().ToString("N");
        var subId = $"{prefix}-sub";
        await SQLiteHelper.Instance.InsertAllAsync([
            CreateProfile($"{prefix}-failed", subId, "10.0.0.1"),
            CreateProfile($"{prefix}-working", subId, "10.0.0.2"),
        ]);
        ProfileExManager.Instance.SetTestDelay($"{prefix}-failed", -1);
        ProfileExManager.Instance.SetTestDelay($"{prefix}-working", 50);
        config.SubIndexId = subId;
        config.IndexId = $"{prefix}-{active}";
        try
        {
            var viewModel = new ProfilesViewModel();
            var reloads = 0;
            using var subscription = viewModel.ReloadRequested.AsObservable().Subscribe(_ => reloads++);

            await viewModel.RemoveInvalidServerResult();

            await reloads.Should().BeEqualTo(expectedReloads);
            await (await ConfigDbQuery.ProfileItems(subId) ?? []).Should().HaveCount(1);
        }
        finally
        {
            await ConfigDbHandler.RemoveServersViaSubid(subId, false);
        }
    }

    private static ProfileItem CreateProfile(string indexId, string subId, string address) => new()
    {
        IndexId = indexId,
        ConfigType = EConfigType.Trojan,
        CoreType = ECoreType.Xray,
        Remarks = indexId,
        Address = address,
        Port = 443,
        Password = "secret",
        Network = nameof(ETransport.raw),
        StreamSecurity = string.Empty,
        Subid = subId,
    };
}
