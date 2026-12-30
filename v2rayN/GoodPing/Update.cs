using System.ComponentModel;
using System.Reflection;

namespace GoodPing;

/// <summary>A newer version of the app than this one, as the API announces it.</summary>
/// <param name="Required">Until it is installed, the app is of no use.</param>
public sealed record Update(string Version, bool Required, Uri Link)
{
    /// <summary>The version of this app, such as 1.0. It stands in GoodPing.csproj.</summary>
    public static string Current { get; } =
        typeof(Update).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    /// <summary>
    /// The build this Windows needs: by Windows itself, not by the build that runs, as Tun mode only works
    /// with the one for the same architecture. Windows on ARM runs the 64-bit one.
    /// </summary>
    public static string Architecture =>
        RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X86 ? "x86" : "x64";

    /// <summary>Null when the answer has nothing newer, or no link for this kind of Windows.</summary>
    public static Update? Find(string body, string current, string architecture)
    {
        try
        {
            var windows = JsonNode.Parse(body)?["update"]?["windows"];
            var version = windows?["version"]?.GetValue<string>().Trim() ?? "";
            var link = windows?["links"]?[architecture]?.GetValue<string>();
            return Compare(version, current) > 0
                && Uri.TryCreate(link, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
                ? new Update(version.TrimStart('v', 'V'), windows?["required"]?.GetValue<bool>() == true, address)
                : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            // A mistake there must not keep anyone from connecting.
            Trace.WriteLine(e);
            return null;
        }
    }

    /// <summary>By the numbers: 1.10 is newer than 1.9, and 1.0 the same as 1.</summary>
    internal static int Compare(string one, string other)
    {
        static int[] Numbers(string version)
        {
            return version.TrimStart('v', 'V').Split('.').Select(t => int.Parse(t, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
        }

        var a = Numbers(one);
        var b = Numbers(other);
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var order = a.ElementAtOrDefault(i).CompareTo(b.ElementAtOrDefault(i));
            if (order != 0)
            {
                return order;
            }
        }
        return 0;
    }
}

public interface IUpdater
{
    /// <summary>The link is a setup that the app can fetch and run. Anything else is for the browser.</summary>
    bool CanInstall(Uri link);

    /// <param name="progress">From 0 to 100.</param>
    Task<string> Download(Uri link, int? proxyPort, IProgress<double> progress, CancellationToken cancel);

    /// <summary>Starts the setup, which closes the app and opens the new one. False when the user refuses.</summary>
    bool Install(string file);

    void OpenBrowser(Uri link);
}

public sealed class Updater(string folder) : IUpdater
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(30);

    public bool CanInstall(Uri link)
    {
        // What comes over plain HTTP may have been changed on the way.
        return (link.Scheme == "https" || link.IsLoopback) && link.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> Download(Uri link, int? proxyPort, IProgress<double> progress, CancellationToken cancel)
    {
        try
        {
            return await Fetch(link, null, progress, cancel);
        }
        catch (Exception e) when (proxyPort is not null && !cancel.IsCancellationRequested)
        {
            Trace.WriteLine(e);
            return await Fetch(link, proxyPort, progress, cancel);
        }
    }

    private async Task<string> Fetch(Uri link, int? proxyPort, IProgress<double> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "GoodPingVPN-setup.exe");
        using var client = Http.Client(proxyPort, _patience);
        using var response = await client.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;

        using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        await using var output = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var buffer = new byte[1 << 16];
        while (true)
        {
            silence.CancelAfter(_patience);
            var count = await input.ReadAsync(buffer, silence.Token);
            if (count == 0)
            {
                break;
            }
            await output.WriteAsync(buffer.AsMemory(0, count), cancel);
            if (total > 0)
            {
                progress.Report(100.0 * output.Length / total.Value);
            }
        }

        // A page of an error or of a login is not a program.
        output.Position = 0;
        if ((total is not null && output.Length != total) || output.ReadByte() != 'M' || output.ReadByte() != 'Z')
        {
            throw new InvalidDataException("not a whole program");
        }
        return file;
    }

    public bool Install(string file)
    {
        try
        {
            // "update" makes setup.iss open the app at the end.
            using var process = Process.Start(new ProcessStartInfo(file, "/SILENT /SUPPRESSMSGBOXES /update=1") { UseShellExecute = true });
            return process is not null;
        }
        catch (Win32Exception e)
        {
            Trace.WriteLine(e);
            return false;
        }
    }

    public void OpenBrowser(Uri link)
    {
        Support.OpenLink(link.AbsoluteUri);
    }

    /// <summary>The setup of the last update is of no use any more.</summary>
    public void CleanUp()
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It may still be ending. The next start takes it away.
            Trace.WriteLine(e);
        }
    }
}
