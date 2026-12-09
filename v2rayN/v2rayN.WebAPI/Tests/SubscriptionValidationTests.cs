using v2rayN.WebAPI.Contracts;
using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

public class SubscriptionValidationTests
{
    [Test]
    public async Task AliasOnlySubscriptionIsValid()
    {
        var valid = V2rayRuntime.TryValidateSubscription(new SubscriptionInput("Manual group", string.Empty), out var code, out _);

        await valid.Should().BeTrue();
        await (code == "ok").Should().BeTrue();
    }

    [Test]
    public async Task NonEmptySubscriptionUrlStillRequiresAbsoluteHttpOrHttps()
    {
        var valid = V2rayRuntime.TryValidateSubscription(new SubscriptionInput("Remote group", "not-a-url"), out var code, out _);

        await valid.Should().BeFalse();
        await (code == "subscription_url_invalid").Should().BeTrue();
    }

    [Test]
    public async Task ExplicitSubscriptionRequiresUrlAndUnknownTypesAreRejected()
    {
        var missingUrl = new SubscriptionInput("Subscription", " ", Type: ESubItemType.Subscription);
        var unknownType = new SubscriptionInput("Group", "", Type: (ESubItemType)0);

        await V2rayRuntime.TryValidateSubscription(missingUrl, out var urlCode, out _).Should().BeFalse();
        await urlCode.Should().BeEqualTo("subscription_url_invalid");
        await V2rayRuntime.TryValidateSubscription(unknownType, out var typeCode, out _).Should().BeFalse();
        await typeCode.Should().BeEqualTo("subscription_type_invalid");
    }

    [Test]
    public async Task TypeIsPreservedOrInferredForLegacyClientsAndCanBeSwitchedExplicitly()
    {
        var existing = new SubItem { Id = "group", Remarks = "Group", Url = "https://example.test/sub", SubItemType = ESubItemType.Group };
        var unchanged = V2rayRuntime.ToSubItem(new SubscriptionInput("Group", existing.Url), existing);
        var switched = V2rayRuntime.ToSubItem(new SubscriptionInput("Group", existing.Url, Type: ESubItemType.Subscription), existing);
        var legacyChanged = V2rayRuntime.ToSubItem(new SubscriptionInput("Group", "https://example.test/new"), existing);
        var legacyNewGroup = V2rayRuntime.ToSubItem(new SubscriptionInput("Group", ""), null);
        var legacyNewSubscription = V2rayRuntime.ToSubItem(new SubscriptionInput("Group", existing.Url), null);

        await unchanged.SubItemType.Should().BeEqualTo(ESubItemType.Group);
        await switched.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
        await switched.Url.Should().BeEqualTo(existing.Url);
        await V2rayRuntime.ToSubscriptionView(switched).Type.Should().BeEqualTo(ESubItemType.Subscription);
        await legacyChanged.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
        await legacyNewGroup.SubItemType.Should().BeEqualTo(ESubItemType.Group);
        await legacyNewSubscription.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
    }

    [Test]
    public async Task ValidAndEmptySubscriptionRequestHeadersAreAccepted()
    {
        foreach (var requestHeaders in new string?[] { "{\"X-Test\":\"value\"}", null, string.Empty, "  " })
        {
            var valid = V2rayRuntime.TryValidateSubscription(
                new SubscriptionInput("Remote group", "", RequestHeaders: requestHeaders), out var code, out _);

            await valid.Should().BeTrue();
            await code.Should().BeEqualTo("ok");
        }
    }

    [Test]
    public async Task InvalidSubscriptionRequestHeadersAreRejectedAsInvalidInput()
    {
        var valid = V2rayRuntime.TryValidateSubscription(
            new SubscriptionInput("Remote group", "", RequestHeaders: "[\"not-an-object\"]"), out var code, out var messageKey);

        await valid.Should().BeFalse();
        await code.Should().BeEqualTo("subscription_headers_invalid");
        await messageKey.Should().BeEqualTo(ApiMessageKeys.CommonInvalidInput);
    }

    [Test]
    public async Task InvalidRequestHeadersAreRejectedBeforeDatabaseAccess()
    {
        var runtime = new V2rayRuntime(null!, null!, null!, null!, null!);

        var result = await runtime.UpdateSubscriptionAsync("existing-subscription",
            new SubscriptionInput("Changed subscription", "", RequestHeaders: "[]"));

        await result.Success.Should().BeFalse();
        await result.Code.Should().BeEqualTo("subscription_headers_invalid");
    }

    [Test]
    public async Task OmittedPreResolverIsPreservedAndEmptyValueClearsIt()
    {
        var existing = new SubItem
        {
            Id = "pre-resolver-subscription",
            Remarks = "Existing subscription",
            Url = "https://example.test/subscription",
            PreResolver = "119.29.29.29",
        };
        var legacyInput = new SubscriptionInput("Existing subscription", "https://example.test/subscription");
        var clearedInput = new SubscriptionInput("Existing subscription", "https://example.test/subscription", PreResolver: string.Empty);
        var changedInput = new SubscriptionInput("Existing subscription", "https://example.test/subscription", PreResolver: "8.8.8.8");

        var legacyUpdated = V2rayRuntime.ToSubItem(legacyInput, existing);
        var clearedUpdated = V2rayRuntime.ToSubItem(clearedInput, existing);
        var changedUpdated = V2rayRuntime.ToSubItem(changedInput, existing);

        await legacyUpdated.PreResolver.Should().BeEqualTo("119.29.29.29");
        await clearedUpdated.PreResolver.Should().BeEqualTo(string.Empty);
        await changedUpdated.PreResolver.Should().BeEqualTo("8.8.8.8");
        await V2rayRuntime.ToSubscriptionView(legacyUpdated).PreResolver.Should().BeEqualTo("119.29.29.29");
    }

    [Test]
    public async Task SubscriptionUpdateCanClearCustomCoreTypeAndReloadAsNone()
    {
        var existing = new SubItem
        {
            Id = "existing-subscription",
            Remarks = "Existing subscription",
            Url = "https://example.test/subscription",
            CustomCoreType = ECoreType.mihomo,
        };
        var input = new SubscriptionInput("Existing subscription", "https://example.test/subscription",
            PreSocksPort: 10809, CustomCoreType: null);

        var updated = V2rayRuntime.ToSubItem(input, existing);
        var reloaded = V2rayRuntime.ToSubscriptionView(updated);

        await (existing.CustomCoreType == ECoreType.mihomo).Should().BeTrue();
        await (updated.CustomCoreType is null).Should().BeTrue();
        await (reloaded.CustomCoreType is null).Should().BeTrue();
        await updated.PreSocksPort.Should().BeEqualTo(10809);
    }
}
