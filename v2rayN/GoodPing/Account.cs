namespace GoodPing;

/// <param name="Name">The name the API gives it, for the user to see.</param>
public sealed record Server(bool Nim, string Name, JsonObject Config);

/// <summary>What the API says about one user: the servers, the traffic and the time.</summary>
public sealed class Account
{
    public required string User { get; init; }

    /// <summary>Blocked in the panel.</summary>
    public bool IsBanned { get; init; }

    /// <summary>In bytes.</summary>
    public long Used { get; init; }

    /// <summary>In bytes, 0 for no limit.</summary>
    public long Total { get; init; }

    /// <summary>In Unix seconds, 0 for no limit.</summary>
    public long Expire { get; init; }

    public required IReadOnlyList<Server> Servers { get; init; }

    public long Left => Math.Max(0, Total - Used);

    public bool IsUsedUp => Total > 0 && Used >= Total;

    public bool IsExpired(DateTimeOffset now)
    {
        return Expire > 0 && now.ToUnixTimeSeconds() >= Expire;
    }

    public int DaysLeft(DateTimeOffset now)
    {
        return (int)Math.Clamp(Math.Ceiling((Expire - now.ToUnixTimeSeconds()) / 86400.0), 0, 99999);
    }

    /// <param name="body">
    /// The "account" with its numbers, and the "servers": Xray configs, each with a "type": "vip" or "nim".
    /// </param>
    public static Account Parse(string user, string body)
    {
        if (JsonNode.Parse(body) is not JsonObject answer || answer["account"] is not JsonObject account || answer["servers"] is not JsonArray configs)
        {
            throw new FormatException("not an account");
        }

        long Number(string name)
        {
            return Math.Clamp(account[name]?.GetValue<long>() ?? 0, 0, long.MaxValue / 4);
        }

        var servers = new List<Server>();
        foreach (var config in configs.OfType<JsonObject>())
        {
            var type = config["type"]?.GetValue<string>().ToLowerInvariant() ?? "vip";
            if (type is "vip" or "nim" && config["outbounds"] is JsonArray)
            {
                var nim = type == "nim";
                var name = config["remarks"]?.GetValue<string>().Trim() ?? "";
                servers.Add(new Server(nim, name.Length > 0 ? name : Texts.Digits($"سرور {servers.Count(t => t.Nim == nim) + 1}"), config));
            }
        }

        return new Account
        {
            User = user,
            IsBanned = account["blocked"]?.GetValue<bool>() == true,
            Used = Number("upload") + Number("download"),
            Total = Number("total"),
            Expire = Number("expire"),
            Servers = servers,
        };
    }
}
