namespace ServiceLib.Handler.Fmt;

public class TrojanFmt : BaseFmt
{
    private static readonly List<string> _insecureQueryKeys = new() { "allowInsecure", "insecure" };

    public static ProfileItem? Resolve(string str, out string msg)
    {
        msg = ResUI.ConfigurationFormatIncorrect;

        ProfileItem item = new()
        {
            ConfigType = EConfigType.Trojan
        };

        var url = Utils.TryUri(str);
        if (url == null)
        {
            return null;
        }

        item.Address = url.IdnHost;
        item.Port = url.Port;
        item.Remarks = url.GetComponents(UriComponents.Fragment, UriFormat.Unescaped);
        item.Password = Utils.UrlDecode(url.UserInfo);

        var query = Utils.ParseQueryString(url.Query);
        if (_insecureQueryKeys.Any(q => GetQueryValue(query, q) == "1"))
        {
            item.AllowInsecure = Global.StringTrue;
        }
        ResolveUriQuery(query, ref item);

        // Trojan defaults to TLS later, when the server is added (AddTrojanServer), so the
        // transport-security check cannot be applied at parse time.
        return item;
    }

    public static string? ToUri(ProfileItem? item)
    {
        if (item == null)
        {
            return null;
        }
        var remark = string.Empty;
        if (item.Remarks.IsNotEmpty())
        {
            remark = "#" + Utils.UrlEncode(item.Remarks);
        }
        var dicQuery = new Dictionary<string, string>();
        if (item.GetAllowInsecure())
        {
            _insecureQueryKeys.ForEach(q => dicQuery.Add(q, "1"));
        }
        ToUriQuery(item, null, ref dicQuery);

        return ToUri(EConfigType.Trojan, item.Address, item.Port, item.Password, dicQuery, remark);
    }
}
