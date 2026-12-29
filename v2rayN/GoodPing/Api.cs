using System.Net;
using System.Reflection;

namespace GoodPing;

public enum ApiError
{
    NoAddress,
    UnknownUser,
    Unreachable,
}

public sealed class ApiException(ApiError error, Exception? cause = null) : Exception(error.ToString(), cause)
{
    public ApiError Error => error;
}

/// <summary>The answer of the API, as it came. It is also what is kept for the times the API can't be reached.</summary>
public sealed record ApiAnswer(string User, string UserInfo, string Body)
{
    public Account ToAccount()
    {
        return Account.Parse(User, UserInfo, Body);
    }
}

public interface IApi
{
    /// <param name="proxyPort">The local proxy of the app, tried when the API doesn't answer directly.</param>
    Task<ApiAnswer> Get(string user, int? proxyPort, CancellationToken cancel);
}

public sealed class Api(string address) : IApi
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(12);

    /// <summary>The address in api.txt next to the app, or else the one the app was built with.</summary>
    public static string FindAddress()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "api.txt");
        if (File.Exists(file))
        {
            var line = File.ReadLines(file).Select(t => t.Trim()).FirstOrDefault(t => t.Length > 0);
            if (line is not null)
            {
                return line;
            }
        }
        return typeof(Api).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(t => t.Key == "Api")?.Value ?? "";
    }

    /// <summary>The name in a login: the name itself, name@goodping.com, or a link of the API with ?email=name.</summary>
    public static string? FindUser(string text)
    {
        text = text.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var link) && link.Scheme is "http" or "https")
        {
            text = link.Query.TrimStart('?').Split('&')
                .Where(t => t.StartsWith("email=", StringComparison.OrdinalIgnoreCase))
                .Select(t => Uri.UnescapeDataString(t["email=".Length..])).FirstOrDefault() ?? "";
        }
        var name = text.Split('@')[0].Trim();
        return name.Length is > 0 and <= 128 && !name.Any(t => char.IsWhiteSpace(t) || char.IsControl(t)) ? name : null;
    }

    /// <summary>The link for a user: the address may be of the site, or of the API itself.</summary>
    internal static Uri? Link(string address, string user)
    {
        address = address.Trim();
        if (address.Length == 0)
        {
            return null;
        }
        if (!address.Contains("://"))
        {
            address = "https://" + address;
        }
        address = address.Split('?')[0].TrimEnd('/');
        if (!Uri.TryCreate(address, UriKind.Absolute, out var site) || site.Scheme is not ("http" or "https"))
        {
            return null;
        }
        if (site.AbsolutePath == "/")
        {
            address += "/sub";
        }
        return new Uri($"{address}?info=0&email={Uri.EscapeDataString(user)}");
    }

    public async Task<ApiAnswer> Get(string user, int? proxyPort, CancellationToken cancel)
    {
        var link = Link(address, user) ?? throw new ApiException(ApiError.NoAddress);
        try
        {
            return await Fetch(link, user, null, cancel);
        }
        catch (ApiException e) when (e.Error == ApiError.Unreachable && proxyPort is not null)
        {
            return await Fetch(link, user, proxyPort, cancel);
        }
    }

    private static async Task<ApiAnswer> Fetch(Uri link, string user, int? proxyPort, CancellationToken cancel)
    {
        using var client = Http.Client(proxyPort, _timeout);
        try
        {
            using var response = await client.GetAsync(link, cancel);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new ApiException(ApiError.UnknownUser);
            }
            response.EnsureSuccessStatusCode();
            var userInfo = response.Headers.TryGetValues("Subscription-Userinfo", out var values) ? values.First() : "";
            var answer = new ApiAnswer(user, userInfo, await response.Content.ReadAsStringAsync(cancel));
            _ = answer.ToAccount();
            return answer;
        }
        catch (Exception e) when (e is not ApiException && !cancel.IsCancellationRequested)
        {
            throw new ApiException(ApiError.Unreachable, e);
        }
    }
}

internal static class Http
{
    /// <summary>A client that ignores the system proxy.</summary>
    public static HttpClient Client(int? proxyPort, TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = proxyPort is not null,
            Proxy = proxyPort is null ? null : new WebProxy("127.0.0.1", proxyPort.Value),
            ConnectTimeout = timeout,
        };
        return new HttpClient(handler) { Timeout = timeout };
    }
}
