namespace ServiceLib.Common;

/// <summary>
///     Whisper carries a RAW (TCP) connection inside DNS-shaped UDP packets, and Echo inside pings.
///     Both are TCP masks of the Xray built from xray-whisper in this repository; stock Xray and
///     sing-box do not have them. A profile asks for one with the RAW header type of its name, Host
///     being Whisper's domain and Path the server's public key, or with the mask itself in its
///     finalmask JSON.
/// </summary>
public static class WhisperMask
{
    private static readonly List<string> Types = [Global.RawHeaderWhisper, Global.RawHeaderEcho];

    /// <summary>
    ///     Destinations of the core's own DNS queries that TUN mode still has to answer while a
    ///     Whisper node is in use. The node itself is at a public address.
    /// </summary>
    public static readonly List<string> PrivateNetworks =
    [
        "10.0.0.0/8",
        "100.64.0.0/10",
        "127.0.0.0/8",
        "169.254.0.0/16",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "::1/128",
        "fc00::/7",
        "fe80::/10"
    ];

    /// <summary>"whisper" or "echo" for a profile that uses it, null for the others.</summary>
    public static string? TypeOf(ProfileItem? item)
    {
        if (item == null)
        {
            return null;
        }
        // A mask in the finalmask JSON is the one that is used.
        if (FindMask(item) is { } mask)
        {
            return mask["type"]!.GetValue<string>();
        }
        return item.GetNetwork() == nameof(ETransport.raw)
               && item.GetTransportExtra().RawHeaderType is { } type
               && Types.Contains(type)
            ? type
            : null;
    }

    public static bool IsUsedBy(ProfileItem? item)
    {
        return TypeOf(item) != null;
    }

    /// <summary>
    ///     Whether the profile goes through Whisper or Echo to a server whose key is checked. That encrypts
    ///     and authenticates as TLS does, so VLESS needs nothing more inside.
    /// </summary>
    public static bool IsSecure(ProfileItem? item)
    {
        if (item == null || !IsUsedBy(item))
        {
            return false;
        }
        // A mask in the finalmask JSON is the one that is used.
        if (FindMask(item) is { } mask)
        {
            return mask["settings"] is JsonObject settings
                   && settings["key"] is JsonValue value
                   && value.TryGetValue<string>(out var key)
                   && key.IsNotEmpty();
        }
        return item.GetTransportExtra().Path?.TrimEx().IsNotEmpty() == true;
    }

    /// <summary>
    ///     Returns the finalmask with Whisper or Echo as its first TCP mask, where it has to be.
    /// </summary>
    public static JsonObject AddTo(JsonObject? finalmask, string type, string? domain, string? key)
    {
        finalmask ??= new JsonObject();
        if (FindMask(finalmask) != null)
        {
            return finalmask;
        }

        var mask = new JsonObject { ["type"] = type };
        var settings = new JsonObject();
        if (type == Global.RawHeaderWhisper && domain.IsNotEmpty())
        {
            settings["domain"] = domain;
        }
        if (key.IsNotEmpty())
        {
            settings["key"] = key;
        }
        if (settings.Count > 0)
        {
            mask["settings"] = settings;
        }
        if (finalmask["tcp"] is JsonArray masks)
        {
            masks.Insert(0, mask);
        }
        else
        {
            finalmask["tcp"] = new JsonArray(mask);
        }
        return finalmask;
    }

    private static JsonObject? FindMask(ProfileItem item)
    {
        return item.Finalmask.IsNotEmpty() && Types.Any(item.Finalmask.Contains)
            ? FindMask(JsonUtils.ParseJson(item.Finalmask) as JsonObject)
            : null;
    }

    private static JsonObject? FindMask(JsonObject? finalmask)
    {
        return (finalmask?["tcp"] as JsonArray)?
            .OfType<JsonObject>()
            .FirstOrDefault(mask => mask["type"] is JsonValue value
                                    && value.TryGetValue<string>(out var type)
                                    && Types.Contains(type));
    }
}
