using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

public class RuntimeRequestOperationPolicyTests
{
    [Test]
    [Arguments("GET", "/api/status")]
    [Arguments("GET", "/api/operations")]
    [Arguments("GET", "/api/logs")]
    [Arguments("GET", "/api/logs/page")]
    public async Task ReadOnlyRuntimeEndpointsUseObservationLeases(string method, string path)
    {
        await RuntimeRequestOperationPolicy.Classify(method, path)
            .Should().BeEqualTo(RuntimeRequestOperationKind.Observation);
    }

    [Test]
    [Arguments("POST", "/api/core/xray/update")]
    [Arguments("POST", "/api/core-updates/Xray/update")]
    [Arguments("POST", "/api/core-updates/sing_box/update")]
    [Arguments("POST", "/api/core/geo/update")]
    [Arguments("POST", "/api/speedtests")]
    [Arguments("POST", "/api/subscriptions/example/update")]
    [Arguments("POST", "/api/backup/restore")]
    [Arguments("POST", "/api/backup/webdav/restore")]
    [Arguments("POST", "/api/settings/regional-presets/Default")]
    [Arguments("POST", "/api/settings/regional-presets/Russia")]
    [Arguments("POST", "/api/settings/regional-presets/Iran")]
    [Arguments("DELETE", "/api/speedtests")]
    [Arguments("POST", "/api/latency/stop")]
    public async Task LongRunningRequestStartsItsOwnBackgroundLease(string method, string path)
    {
        await RuntimeRequestOperationPolicy.Classify(method, path)
            .Should().BeEqualTo(RuntimeRequestOperationKind.Background);
    }

    [Test]
    [Arguments("GET", "/api/backup/download")]
    [Arguments("POST", "/api/backup/webdav")]
    public async Task BackupSnapshotRequestsUseExclusiveLeases(string method, string path)
    {
        await RuntimeRequestOperationPolicy.Classify(method, path)
            .Should().BeEqualTo(RuntimeRequestOperationKind.Exclusive);
    }

    [Test]
    [Arguments("PUT", "/api/settings/apply")]
    [Arguments("PUT", "/api/settings/inbound")]
    [Arguments("PUT", "/api/settings/dns/profiles/xray")]
    [Arguments("POST", "/api/settings/routing-profiles/import")]
    public async Task CoreAffectingSettingsUseExclusiveMutationLeasesWithReadOnlyStatusAccess(string method, string path)
    {
        await RuntimeRequestOperationPolicy.Classify(method, path)
            .Should().BeEqualTo(RuntimeRequestOperationKind.ExclusiveReadOnly);
    }

    [Test]
    public async Task OtherApiRequestsUseSharedLeases()
    {
        await RuntimeRequestOperationPolicy.Classify("POST", "/api/core/start")
            .Should().BeEqualTo(RuntimeRequestOperationKind.Shared);
    }

    [Test]
    [Arguments("POST", "/api/core-updates/batch", nameof(RuntimeRequestOperationKind.Background))]
    [Arguments("POST", "/api/Core-Updates/Batch", nameof(RuntimeRequestOperationKind.Background))]
    [Arguments("POST", "/api/Backup/Restore", nameof(RuntimeRequestOperationKind.Background))]
    [Arguments("POST", "/api/backup/webdav/RESTORE", nameof(RuntimeRequestOperationKind.Background))]
    [Arguments("POST", "/api/settings/Regional-Presets/Default", nameof(RuntimeRequestOperationKind.Background))]
    [Arguments("POST", "/api/Core-Updates/Xray/Update", nameof(RuntimeRequestOperationKind.Background))]
    [Arguments("GET", "/api/Status", nameof(RuntimeRequestOperationKind.Observation))]
    [Arguments("GET", "/api/Backup/Download", nameof(RuntimeRequestOperationKind.Exclusive))]
    [Arguments("PUT", "/api/Settings/Apply", nameof(RuntimeRequestOperationKind.ExclusiveReadOnly))]
    public async Task RouteClassificationMatchesAspNetCoreCaseInsensitively(
        string method,
        string path,
        string expectedKind)
    {
        var expected = Enum.Parse<RuntimeRequestOperationKind>(expectedKind);
        await RuntimeRequestOperationPolicy.Classify(method, path)
            .Should().BeEqualTo(expected);
    }
}
