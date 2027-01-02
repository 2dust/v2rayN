namespace ServiceLib.Tests.CoreConfig.Context;

public class CoreConfigContextBuilderTests
{
    [Test]
    public async Task ResolveNodeAsync_DirectCycleDependency_ShouldFailWithCycleError()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var groupAId = NewId("group-a");
        var groupBId = NewId("group-b");
        var groupA = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, groupAId, "group-a", [groupBId]);
        var groupB = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, groupBId, "group-b", [groupAId]);

        await UpsertProfilesAsync(groupA, groupB);

        var context = CoreConfigTestFactory.CreateContext(config, groupA, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, groupA, false);

        await validatorResult.Success.Should().BeFalse();
        await validatorResult.Errors.Should().Contain(ContainsCycleDependencyMessage);
        await context.AllProxiesMap.Should().NotContainKey(groupA.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(groupB.IndexId);
    }

    [Test]
    public async Task ResolveNodeAsync_IndirectCycleDependency_ShouldFailWithCycleError()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var groupAId = NewId("group-a");
        var groupBId = NewId("group-b");
        var groupCId = NewId("group-c");
        var groupA = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, groupAId, "group-a", [groupBId]);
        var groupB = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, groupBId, "group-b", [groupCId]);
        var groupC = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, groupCId, "group-c", [groupAId]);

        await UpsertProfilesAsync(groupA, groupB, groupC);

        var context = CoreConfigTestFactory.CreateContext(config, groupA, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, groupA, false);

        await validatorResult.Success.Should().BeFalse();
        await validatorResult.Errors.Should().Contain(ContainsCycleDependencyMessage);
        await context.AllProxiesMap.Should().NotContainKey(groupA.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(groupB.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(groupC.IndexId);
    }

    [Test]
    public async Task ResolveNodeAsync_CycleWithValidBranch_ShouldSkipCycleAndKeepValidChild()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var groupAId = NewId("group-a");
        var groupBId = NewId("group-b");
        var leafId = NewId("leaf");
        var groupA = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, groupAId, "group-a", [groupBId, leafId]);
        var groupB = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, groupBId, "group-b", [groupAId]);
        var leaf = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, leafId, "leaf");

        await UpsertProfilesAsync(groupA, groupB, leaf);

        var context = CoreConfigTestFactory.CreateContext(config, groupA, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, groupA, false);

        await validatorResult.Success.Should().BeTrue();
        await validatorResult.Errors.Should().BeEmpty();
        await validatorResult.Warnings.Should().Contain(ContainsCycleDependencyMessage);

        await context.AllProxiesMap.Should().ContainKey(leaf.IndexId);
        await context.AllProxiesMap.Should().ContainKey(groupA.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(groupB.IndexId);
        await groupA.GetProtocolExtra().ChildItems.Should().BeEqualTo(leaf.IndexId);
    }

    [Test]
    public async Task ResolveNodeAsync_PolicyGroup_SameTypeChildrenMergedAndAllDuplicatesRemoved()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var childGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-child"),
            "group-child", [n1.IndexId, n2.IndexId]);
        var innerGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-inner"),
            "group-inner", [childGroup.IndexId, n2.IndexId]);
        var rootGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-root"),
            "group-root", [innerGroup.IndexId, n1.IndexId]);

        await UpsertProfilesAsync(rootGroup, innerGroup, childGroup, n1, n2);

        var context = CoreConfigTestFactory.CreateContext(config, rootGroup, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootGroup, false);

        await validatorResult.Success.Should().BeTrue();
        await GetChildIndexIds(rootGroup).SequenceEqual([n1.IndexId, n2.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().ContainKey(rootGroup.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(innerGroup.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(childGroup.IndexId);
        await context.AllProxiesMap.Keys.Any(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeFalse();
    }

    [Test]
    public async Task ResolveNodeAsync_DifferentTypeNestedGroup_ShouldBeReplacedByOneVirtualGroup()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var n3 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n3"), "node-3");
        var childGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-child"),
            "group-child", [n1.IndexId, n2.IndexId]);
        var innerGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-inner"),
            "group-inner", [childGroup.IndexId, n1.IndexId]);
        var rootChain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-root"),
            "chain-root", [n3.IndexId, innerGroup.IndexId]);

        await UpsertProfilesAsync(rootChain, innerGroup, childGroup, n1, n2, n3);

        var context = CoreConfigTestFactory.CreateContext(config, rootChain, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootChain, false);

        await validatorResult.Success.Should().BeTrue();
        var rootChildren = GetChildIndexIds(rootChain);
        await rootChildren.Count.Should().BeEqualTo(2);
        await rootChildren[0].Should().BeEqualTo(n3.IndexId);
        await rootChildren[1].StartsWith("inner-", StringComparison.Ordinal).Should().BeTrue();
        await context.AllProxiesMap.Should().ContainKey(rootChildren[1]);
        var virtualGroup = context.AllProxiesMap[rootChildren[1]];
        await virtualGroup.ConfigType.Should().BeEqualTo(EConfigType.PolicyGroup);
        await virtualGroup.Remarks.Should().BeEqualTo(innerGroup.Remarks);
        await GetChildIndexIds(virtualGroup).SequenceEqual([n1.IndexId, n2.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().NotContainKey(innerGroup.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(childGroup.IndexId);
        await context.AllProxiesMap.Keys.Count(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeEqualTo(1);
    }

    [Test]
    public async Task ResolveNodeAsync_ProxyChain_OnlyAdjacentDuplicatesRemoved()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var chainA = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-a"),
            "chain-a", [n1.IndexId]);
        var chainB = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-b"),
            "chain-b", [n1.IndexId, n2.IndexId]);
        var rootChain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-root"),
            "chain-root", [chainA.IndexId, chainB.IndexId, n1.IndexId]);

        await UpsertProfilesAsync(rootChain, chainA, chainB, n1, n2);

        var context = CoreConfigTestFactory.CreateContext(config, rootChain, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootChain, false);

        await validatorResult.Success.Should().BeTrue();
        await GetChildIndexIds(rootChain).SequenceEqual([n1.IndexId, n2.IndexId, n1.IndexId])
            .Should().BeTrue();
        await validatorResult.Warnings.Should().Contain(w => w.Contains(n1.Remarks, StringComparison.Ordinal));
        await context.AllProxiesMap.Should().NotContainKey(chainA.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(chainB.IndexId);
        await context.AllProxiesMap.Keys.Any(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeFalse();
    }

    [Test]
    public async Task ResolveNodeAsync_SingleNodeGroup_ShouldFlattenToOnlyChild()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var singleNodeChain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-single"),
            "chain-single", [n2.IndexId]);
        var rootGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-root"),
            "group-root", [n1.IndexId, n2.IndexId, singleNodeChain.IndexId]);

        await UpsertProfilesAsync(rootGroup, singleNodeChain, n1, n2);

        var context = CoreConfigTestFactory.CreateContext(config, rootGroup, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootGroup, false);

        await validatorResult.Success.Should().BeTrue();
        await GetChildIndexIds(rootGroup).SequenceEqual([n1.IndexId, n2.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().NotContainKey(singleNodeChain.IndexId);
        await context.AllProxiesMap.Keys.Any(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeFalse();
    }

    [Test]
    public async Task ResolveNodeAsync_MultiLevelSingleNodeGroups_ShouldFlattenToLeafAtParentLayer()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var policyGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-policy"),
            "group-policy", [n2.IndexId]);
        var chain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain"),
            "chain", [policyGroup.IndexId]);
        var rootGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-root"),
            "group-root", [n1.IndexId, chain.IndexId]);

        await UpsertProfilesAsync(rootGroup, chain, policyGroup, n1, n2);

        var context = CoreConfigTestFactory.CreateContext(config, rootGroup, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootGroup, false);

        await validatorResult.Success.Should().BeTrue();
        await GetChildIndexIds(rootGroup).SequenceEqual([n1.IndexId, n2.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().NotContainKey(chain.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(policyGroup.IndexId);
        await context.AllProxiesMap.Keys.Any(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeFalse();
    }

    [Test]
    public async Task ResolveNodeAsync_GroupBecomingSingleAfterDedup_ShouldFlattenWithoutVirtualGroup()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var groupA = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-a"),
            "group-a", [n2.IndexId]);
        var groupB = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-b"),
            "group-b", [n2.IndexId]);
        var innerGroup = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-inner"),
            "group-inner", [groupA.IndexId, groupB.IndexId]);
        var rootChain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-root"),
            "chain-root", [n1.IndexId, innerGroup.IndexId]);

        await UpsertProfilesAsync(rootChain, innerGroup, groupA, groupB, n1, n2);

        var context = CoreConfigTestFactory.CreateContext(config, rootChain, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootChain, false);

        await validatorResult.Success.Should().BeTrue();
        await GetChildIndexIds(rootChain).SequenceEqual([n1.IndexId, n2.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().NotContainKey(innerGroup.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(groupA.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(groupB.IndexId);
        await context.AllProxiesMap.Keys.Any(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeFalse();
    }

    [Test]
    public async Task ResolveNodeAsync_ProxyChainPolicy_ShouldPruneElementsMatchingAdjacentNeighbors()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var n3 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n3"), "node-3");
        var policy = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-policy"),
            "group-policy", [n1.IndexId, n2.IndexId, n3.IndexId]);
        var rootChain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-root"),
            "chain-root", [n1.IndexId, policy.IndexId, n3.IndexId]);

        await UpsertProfilesAsync(rootChain, policy, n1, n2, n3);

        var context = CoreConfigTestFactory.CreateContext(config, rootChain, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootChain, false);

        await validatorResult.Success.Should().BeTrue();
        await GetChildIndexIds(rootChain).SequenceEqual([n1.IndexId, n2.IndexId, n3.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().NotContainKey(policy.IndexId);
        await context.AllProxiesMap.Keys.Any(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeFalse();
    }

    [Test]
    public async Task ResolveNodeAsync_ProxyChainPolicy_PrunedToMultipleEntries_ShouldBecomeVirtualGroup()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var n3 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n3"), "node-3");
        var n4 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n4"), "node-4");
        var policy = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-policy"),
            "group-policy", [n1.IndexId, n2.IndexId, n3.IndexId, n4.IndexId]);
        var rootChain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-root"),
            "chain-root", [n1.IndexId, policy.IndexId, n4.IndexId]);

        await UpsertProfilesAsync(rootChain, policy, n1, n2, n3, n4);

        var context = CoreConfigTestFactory.CreateContext(config, rootChain, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootChain, false);

        await validatorResult.Success.Should().BeTrue();
        var rootChildren = GetChildIndexIds(rootChain);
        await rootChildren.Count.Should().BeEqualTo(3);
        await rootChildren[0].Should().BeEqualTo(n1.IndexId);
        await rootChildren[1].StartsWith("inner-", StringComparison.Ordinal).Should().BeTrue();
        await rootChildren[2].Should().BeEqualTo(n4.IndexId);
        var virtualPolicy = context.AllProxiesMap[rootChildren[1]];
        await virtualPolicy.ConfigType.Should().BeEqualTo(EConfigType.PolicyGroup);
        await GetChildIndexIds(virtualPolicy).SequenceEqual([n2.IndexId, n3.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().NotContainKey(policy.IndexId);
        await context.AllProxiesMap.Keys.Count(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeEqualTo(1);
    }

    [Test]
    public async Task ResolveNodeAsync_ProxyChainPolicy_PrunedToEmpty_ShouldBeRemoved()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var policy = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-policy"),
            "group-policy", [n1.IndexId, n2.IndexId]);
        var rootChain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-root"),
            "chain-root", [n1.IndexId, policy.IndexId, n2.IndexId]);

        await UpsertProfilesAsync(rootChain, policy, n1, n2);

        var context = CoreConfigTestFactory.CreateContext(config, rootChain, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootChain, false);

        await validatorResult.Success.Should().BeTrue();
        await GetChildIndexIds(rootChain).SequenceEqual([n1.IndexId, n2.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().NotContainKey(policy.IndexId);
        await context.AllProxiesMap.Keys.Any(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeFalse();
    }

    [Test]
    public async Task ResolveNodeAsync_AdjacentPoliciesInProxyChain_ShouldPruneSharedElementFromLaterPolicy()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n1"), "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n2"), "node-2");
        var n3 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, NewId("n3"), "node-3");
        var policyA = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-a"),
            "group-a", [n1.IndexId, n2.IndexId]);
        var policyB = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, NewId("group-b"),
            "group-b", [n1.IndexId, n3.IndexId]);
        var rootChain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, NewId("chain-root"),
            "chain-root", [policyA.IndexId, policyB.IndexId]);

        await UpsertProfilesAsync(rootChain, policyA, policyB, n1, n2, n3);

        var context = CoreConfigTestFactory.CreateContext(config, rootChain, ECoreType.Xray);
        context.AllProxiesMap.Clear();

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, rootChain, false);

        await validatorResult.Success.Should().BeTrue();
        var rootChildren = GetChildIndexIds(rootChain);
        await rootChildren.Count.Should().BeEqualTo(2);
        await rootChildren[0].StartsWith("inner-", StringComparison.Ordinal).Should().BeTrue();
        await rootChildren[1].Should().BeEqualTo(n3.IndexId);
        var virtualPolicyA = context.AllProxiesMap[rootChildren[0]];
        await GetChildIndexIds(virtualPolicyA).SequenceEqual([n1.IndexId, n2.IndexId]).Should().BeTrue();
        await context.AllProxiesMap.Should().NotContainKey(policyA.IndexId);
        await context.AllProxiesMap.Should().NotContainKey(policyB.IndexId);
        await context.AllProxiesMap.Keys.Count(k => k.StartsWith("inner-", StringComparison.Ordinal))
            .Should().BeEqualTo(1);
    }

    [Test]
    public async Task ResolveNodeAsync_EchConfigWithDohUrl_ShouldProtectQueryDomainAndDohHost()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, NewId("ech"), "ech-node");
        node.Sni = "edge.example.com";
        node.StreamSecurity = Global.StreamSecurity;
        node.EchConfigList = "cloudflare-ech.com+https://doh.applied-privacy.net/query";

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, node, false);

        await validatorResult.Success.Should().BeTrue();
        await context.ProtectDomainList.Should().Contain("cloudflare-ech.com");
        await context.ProtectDomainList.Should().Contain("doh.applied-privacy.net");
    }

    [Test]
    public async Task ResolveNodeAsync_EchConfigDohUrlWithoutQueryDomain_ShouldProtectDohHost()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, NewId("ech"), "ech-node");
        node.Sni = "edge.example.com";
        node.StreamSecurity = Global.StreamSecurity;
        node.EchConfigList = "https://doh.applied-privacy.net/query";

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, node, false);

        await validatorResult.Success.Should().BeTrue();
        await context.ProtectDomainList.Should().Contain("doh.applied-privacy.net");
        await context.ProtectDomainList.Should().Contain("edge.example.com");
    }

    [Test]
    public async Task ResolveNodeAsync_EchConfigWithIpDohServer_ShouldNotProtectIp()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, NewId("ech"), "ech-node");
        node.Sni = "edge.example.com";
        node.StreamSecurity = Global.StreamSecurity;
        node.EchConfigList = "cloudflare-ech.com+udp://1.1.1.1";

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var (_, validatorResult) = await CoreConfigContextBuilder.ResolveNodeAsync(context, node, false);

        await validatorResult.Success.Should().BeTrue();
        await context.ProtectDomainList.Should().Contain("cloudflare-ech.com");
        await context.ProtectDomainList.Should().NotContain("1.1.1.1");
    }

    private static List<string> GetChildIndexIds(ProfileItem item)
    {
        return (item.GetProtocolExtra().ChildItems ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .ToList();
    }

    private static string NewId(string prefix)
    {
        return $"{prefix}-{Guid.NewGuid():N}";
    }

    private static bool ContainsCycleDependencyMessage(string message)
    {
        return message.Contains("cycle dependency", StringComparison.OrdinalIgnoreCase)
               || message.Contains("循环依赖", StringComparison.Ordinal)
               || message.Contains("循環依賴", StringComparison.Ordinal)
               || message.Contains("циклическую зависимость", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task UpsertProfilesAsync(params ProfileItem[] profiles)
    {
        TestDatabase.Initialize();
        foreach (var profile in profiles)
        {
            await SQLiteHelper.Instance.ReplaceAsync(profile);
        }
    }
}
