namespace GoodPing;

/// <param name="Name">The name the API gives it, for the user to see.</param>
public sealed record Server(bool Nim, string Name, JsonObject Config);

/// <summary>What the API says about one user: the servers, the traffic and the time.</summary>
public sealed class Account
{
    public required string User { get; init; }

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

    /// <param name="userInfo">upload=1; download=2; total=3; expire=4</param>
    /// <param name="body">A list of Xray configs, each with a "type": "vip", "nim" or "info".</param>
    public static Account Parse(string user, string userInfo, string body)
    {
        var numbers = new Dictionary<string, long>();
        foreach (var part in userInfo.Split(';', StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length == 2 && long.TryParse(pair[1], CultureInfo.InvariantCulture, out var number))
            {
                numbers[pair[0].ToLowerInvariant()] = Math.Clamp(number, 0, long.MaxValue / 4);
            }
        }

        if (JsonNode.Parse(body) is not JsonArray configs)
        {
            throw new FormatException("not a list of servers");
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
            Used = numbers.GetValueOrDefault("upload") + numbers.GetValueOrDefault("download"),
            Total = numbers.GetValueOrDefault("total"),
            Expire = numbers.GetValueOrDefault("expire"),
            Servers = servers,
        };
    }
}
