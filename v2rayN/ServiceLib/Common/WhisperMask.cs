namespace ServiceLib.Common;

/// <summary>
///     Whisper carries a RAW (TCP) connection inside DNS-shaped UDP packets. It is a TCP mask of the
///     Xray built from xray-whisper in this repository; stock Xray and sing-box do not have it.
///     A profile asks for it with the RAW header type "whisper", Host being the domain and Path the
///     server's public key, or with the mask itself in its finalmask JSON.
/// </summary>
public static class WhisperMask
{
    public const string Type = "whisper";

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

    public static bool IsUsedBy(ProfileItem? item)
    {
        if (item == null)
        {
            return false;
        }
        if (item.GetNetwork() == nameof(ETransport.raw)
            && item.GetTransportExtra().RawHeaderType == Global.RawHeaderWhisper)
        {
            return true;
        }
        return FindMask(item) != null;
    }

    /// <summary>
    ///     Whether the profile goes through Whisper to a server whose key is checked. That encrypts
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
    ///     Returns the finalmask with Whisper as its first TCP mask, where it has to be.
    /// </summary>
    public static JsonObject AddTo(JsonObject? finalmask, string? domain, string? key)
    {
        finalmask ??= new JsonObject();
        if (FindMask(finalmask) != null)
        {
            return finalmask;
        }

        var mask = new JsonObject { ["type"] = Type };
        var settings = new JsonObject();
        if (domain.IsNotEmpty())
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
        return item.Finalmask.IsNotEmpty() && item.Finalmask.Contains(Type)
            ? FindMask(JsonUtils.ParseJson(item.Finalmask) as JsonObject)
            : null;
    }

    private static JsonObject? FindMask(JsonObject? finalmask)
    {
        return (finalmask?["tcp"] as JsonArray)?
            .OfType<JsonObject>()
            .FirstOrDefault(mask => mask["type"] is JsonValue value
                                    && value.TryGetValue<string>(out var type)
                                    && type == Type);
    }
}
