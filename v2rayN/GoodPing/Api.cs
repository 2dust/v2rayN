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
/// <param name="User">Null for an answer about the newest version only.</param>
public sealed record ApiAnswer(string? User, string Body)
{
    public Account ToAccount()
    {
        return Account.Parse(User ?? throw new FormatException("there is no account in this answer"), Body);
    }
}

public interface IApi
{
    /// <param name="user">Null before the login, to ask for the newest version only.</param>
    /// <param name="proxyPort">The local proxy of the app, tried when the API doesn't answer directly.</param>
    Task<ApiAnswer> Get(string? user, int? proxyPort, CancellationToken cancel);
}

/// <param name="address">Where the API is.</param>
/// <param name="backup">A page with nothing but another address of the API, for when the first doesn't answer.</param>
public sealed class Api(string address, string backup) : IApi
{
    /// <summary>After this long without an answer, the page with the other address is read.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan _backupTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The addresses the app was built with. For a test, a file api.txt next to the app goes before them:
    /// the address on the first line, and the backup, if any, on the second.
    /// </summary>
    public static Api Create()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "api.txt");
        if (File.Exists(file))
        {
            var lines = File.ReadLines(file).Select(t => t.Trim()).Where(t => t.Length > 0).Take(2).ToArray();
            if (lines.Length > 0)
            {
                return new Api(lines[0], lines.ElementAtOrDefault(1) ?? "");
            }
        }
        return new Api(BuiltIn("Api"), BuiltIn("ApiBackup"));
    }

    internal static string BuiltIn(string name)
    {
        return typeof(Api).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(t => t.Key == name)?.Value ?? "";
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

    /// <summary>What to ask at an address, which may also be the one of the subscription.</summary>
    internal static Uri? Link(string address, string? user)
    {
        address = address.Trim('\uFEFF', ' ', '\t', '\r', '\n');
        if (address.Length == 0)
        {
            return null;
        }
        if (!address.Contains("://"))
        {
            address = "https://" + address;
        }
        address = address.Split('?')[0].TrimEnd('/');
        foreach (var page in new[] { "/sub", "/app" })
        {
            if (address.EndsWith(page, StringComparison.OrdinalIgnoreCase))
            {
                address = address[..^page.Length];
            }
        }
        address += "/app";
        if (user is not null)
        {
            address += $"?email={Uri.EscapeDataString(user)}";
        }
        return Uri.TryCreate(address, UriKind.Absolute, out var link) && link.Scheme is "http" or "https" ? link : null;
    }

    public async Task<ApiAnswer> Get(string? user, int? proxyPort, CancellationToken cancel)
    {
        var link = Link(address, user);
        if (link is null && backup.Length == 0)
        {
            throw new ApiException(ApiError.NoAddress);
        }

        ApiException? failure = null;
        foreach (var port in proxyPort is null ? new int?[] { null } : [null, proxyPort])
        {
            if (link is not null)
            {
                try
                {
                    return await Fetch(link, user, port, _patience, cancel);
                }
                catch (ApiException e) when (e.Error == ApiError.Unreachable)
                {
                    failure = e;
                }
            }
            if (backup.Length > 0)
            {
                try
                {
                    return await Fetch(await FindOther(user, port, cancel), user, port, _backupTimeout, cancel);
                }
                catch (ApiException e) when (e.Error == ApiError.Unreachable)
                {
                    failure = e;
                }
            }
        }
        throw failure!;
    }

    private async Task<Uri> FindOther(string? user, int? proxyPort, CancellationToken cancel)
    {
        using var client = Http.Client(proxyPort, _backupTimeout);
        try
        {
            return Link(await client.GetStringAsync(backup, cancel), user) ?? throw new FormatException("not an address");
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            throw new ApiException(ApiError.Unreachable, e);
        }
    }

    private static async Task<ApiAnswer> Fetch(Uri link, string? user, int? proxyPort, TimeSpan timeout, CancellationToken cancel)
    {
        using var client = Http.Client(proxyPort, timeout);
        try
        {
            using var response = await client.GetAsync(link, cancel);
            var body = await response.Content.ReadAsStringAsync(cancel);
            // Any other "not found" comes from something that isn't the API.
            if (response.StatusCode == HttpStatusCode.NotFound && body.Contains("user not found", StringComparison.OrdinalIgnoreCase))
            {
                throw new ApiException(ApiError.UnknownUser);
            }
            response.EnsureSuccessStatusCode();
            var answer = new ApiAnswer(user, body);
            if (user is not null)
            {
                _ = answer.ToAccount();
            }
            else if (JsonNode.Parse(body)?["update"] is null)
            {
                throw new FormatException("not the API");
            }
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
