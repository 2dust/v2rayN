namespace ServiceLib.Handler.Fmt;

public class SocksFmt : BaseFmt
{
    public static ProfileItem? Resolve(string str, out string msg)
    {
        msg = ResUI.ConfigurationFormatIncorrect;

        var item = ResolveSocksNew(str) ?? ResolveSocks(str);
        if (item == null)
        {
            return null;
        }
        if (item.Address.Length == 0 || item.Port == 0)
        {
            return null;
        }

        item.ConfigType = EConfigType.SOCKS;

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
        //new
        var pw = Utils.Base64Encode($"{item.Username}:{item.Password}", true);
        return ToUri(EConfigType.SOCKS, item.Address, item.Port, pw, null, remark);
    }

    private static ProfileItem? ResolveSocks(string result)
    {
        ProfileItem item = new()
        {
            ConfigType = EConfigType.SOCKS
        };
        result = result[Global.ProtocolShares[EConfigType.SOCKS].Length..];
        //remark
        var indexRemark = result.IndexOf('#');
        if (indexRemark > 0)
        {
            try
            {
                item.Remarks = Utils.UrlDecode(result.Substring(indexRemark + 1));
            }
            catch { }
            result = result[..indexRemark];
        }
        //part decode
        var indexS = result.IndexOf('@');
        if (indexS > 0)
        {
        }
        else
        {
            result = Utils.Base64Decode(result);
        }

        // the password may contain '@' and ':'
        var indexAt = result.LastIndexOf('@');
        if (indexAt < 0)
        {
            return null;
        }
        var userInfo = result[..indexAt].Split(':', 2);
        var server = result[(indexAt + 1)..];
        var indexPort = server.LastIndexOf(':');
        if (userInfo.Length != 2 || indexPort < 0)
        {
            return null;
        }
        item.Address = server[..indexPort];
        item.Port = server[(indexPort + 1)..].ToInt();
        item.Username = userInfo[0];
        item.Password = userInfo[1];
        return item;
    }

    private static ProfileItem? ResolveSocksNew(string result)
    {
        var parsedUrl = Utils.TryUri(result);
        // A legacy socks://base64(user:pass@host:port) link has no port of its own, but System.Uri
        // accepts many of them, reading the base64 as the host (and whatever follows a '/' as the
        // path). Leave those to ResolveSocks.
        if (parsedUrl == null || parsedUrl.Port == -1)
        {
            return null;
        }

        ProfileItem item = new()
        {
            Remarks = parsedUrl.GetComponents(UriComponents.Fragment, UriFormat.Unescaped),
            Address = parsedUrl.IdnHost,
            Port = parsedUrl.Port,
        };
        // parse base64 UserInfo
        var rawUserInfo = Utils.UrlDecode(parsedUrl.UserInfo);
        if (rawUserInfo.IsNotEmpty())
        {
            var userInfoParts = rawUserInfo.Contains(':')
                ? rawUserInfo.Split(":", 2)
                : Utils.Base64Decode(rawUserInfo).Split(":", 2);

            if (userInfoParts.Length == 2)
            {
                item.Username = userInfoParts.First();
                item.Password = userInfoParts.Last();
            }
        }

        return item;
    }
}
