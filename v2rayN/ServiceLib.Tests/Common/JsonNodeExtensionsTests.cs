namespace ServiceLib.Tests.Common;

public class JsonNodeExtensionsTests
{
    [Test]
    public async Task GetPath_And_GetString_SupportKeySegmentsAndDotPaths()
    {
        var json = JsonUtils.ParseJson("""
            {
                "downloadSettings": {
                    "address": "example.com",
                    "port": 443,
                    "enabled": true,
                    "nullable": null
                },
                "hosts": {
                    "sub.example.com": "127.0.0.1"
                },
                "items": [1, 2, 3]
            }
            """);

        await json.GetString("downloadSettings", "address").Should().BeEqualTo("example.com");
        await json.GetString("downloadSettings.address").Should().BeEqualTo("example.com");
        await json.GetInt("downloadSettings", "port").Should().BeEqualTo(443);
        await json.GetInt("downloadSettings.port").Should().BeEqualTo(443);
        await json.GetBool("downloadSettings", "enabled").Should().BeEqualTo(true);
        await json.GetBool("downloadSettings.enabled").Should().BeEqualTo(true);

        // Literal dotted key works when passed as a separate segment
        await json.GetString("hosts", "sub.example.com").Should().BeEqualTo("127.0.0.1");

        // No implicit conversions
        await json.GetString("downloadSettings", "port").Should().BeNull();
        await json.GetInt("downloadSettings", "address").Should().BeNull();
        await json.GetBool("downloadSettings", "address").Should().BeNull();

        // Missing, null, non-object traversal, and invalid paths return null without throwing
        await json.GetPath("downloadSettings", "missing").Should().BeNull();
        await json.GetPath("downloadSettings", "nullable").Should().BeNull();
        await json.GetPath("downloadSettings", "address", "nested").Should().BeNull();
        await json.GetPath("items", "0").Should().BeNull();
        await json.GetPath("").Should().BeNull();
        await json.GetPath("downloadSettings..address").Should().BeNull();
        await json.GetPath(".downloadSettings").Should().BeNull();
        await json.GetPath("downloadSettings.").Should().BeNull();

        JsonNode? nullNode = null;
        await nullNode.GetString("a", "b").Should().BeNull();
        await nullNode.GetString("a.b").Should().BeNull();
    }

    [Test]
    public async Task GetOrCreateObject_CreatesNestedObjects_AndSkipsNonObjectNodes()
    {
        var root = new JsonObject
        {
            ["scalar"] = "value",
            ["array"] = new JsonArray(1, 2),
            ["nullChild"] = null
        };

        var sockopt = root.GetOrCreateObject("streamSettings", "sockopt");
        await sockopt.Should().NotBeNull();
        sockopt!["dialerProxy"] = "proxy";

        var dotCreated = root.GetOrCreateObject("extra.downloadSettings.sockopt");
        await dotCreated.Should().NotBeNull();
        dotCreated!["interface"] = "eth0";

        var fromNull = root.GetOrCreateObject("nullChild", "inner");
        await fromNull.Should().NotBeNull();
        fromNull!["ok"] = true;

        await root.GetString("streamSettings", "sockopt", "dialerProxy").Should().BeEqualTo("proxy");
        await root.GetString("extra.downloadSettings.sockopt.interface").Should().BeEqualTo("eth0");
        await root.GetBool("nullChild", "inner", "ok").Should().BeEqualTo(true);

        // Existing non-object nodes must not be overwritten
        await root.GetOrCreateObject("scalar", "child").Should().BeNull();
        await root.GetOrCreateObject("array", "child").Should().BeNull();
        await root.GetString("scalar").Should().BeEqualTo("value");
        await root["array"]!.AsArray().Count.Should().BeEqualTo(2);

        // Root non-object returns null
        JsonNode? arrayRoot = new JsonArray();
        await arrayRoot.GetOrCreateObject("a").Should().BeNull();
        JsonNode? nullRoot = null;
        await nullRoot.GetOrCreateObject("a").Should().BeNull();
    }

    [Test]
    public async Task SetPath_WritesValues_AndRefusesOverwriteOrInvalidPath()
    {
        var root = new JsonObject
        {
            ["scalar"] = "keep"
        };

        await root.SetPath(true, "a", "b", "flag").Should().BeTrue();
        await root.SetPath("hello", "c.d.text").Should().BeTrue();
        await root.SetPath(123, "count").Should().BeTrue();
        await root.SetPath(null, "a", "b", "empty").Should().BeTrue();

        await root.GetBool("a", "b", "flag").Should().BeEqualTo(true);
        await root.GetString("c.d.text").Should().BeEqualTo("hello");
        await root.GetInt("count").Should().BeEqualTo(123);
        await root.GetPath("a", "b", "empty").Should().BeNull();
        await root["a"]!["b"]!.AsObject().ContainsKey("empty").Should().BeTrue();

        // Refuses to overwrite non-object intermediate node
        await root.SetPath(true, "scalar", "child").Should().BeFalse();
        await root.SetPath(true, "scalar.child").Should().BeFalse();
        await root.GetString("scalar").Should().BeEqualTo("keep");

        // Rejects invalid paths without mutating root
        await root.SetPath(true).Should().BeFalse();
        await root.SetPath(true, "").Should().BeFalse();
        await root.SetPath(true, "x..y").Should().BeFalse();
        await root.SetPath(true, "x", "").Should().BeFalse();
        await root.ContainsKey("x").Should().BeFalse();

        // Non-object root fails safely
        JsonNode? scalarRoot = JsonValue.Create("text");
        await scalarRoot.SetPath(true, "a").Should().BeFalse();
    }
}
