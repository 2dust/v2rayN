using System.Security.Cryptography;

namespace GoodPing;

/// <summary>What the app keeps between two runs.</summary>
public sealed class Settings
{
    public bool Nim { get; set; }

    public int VipIndex { get; set; }

    public int NimIndex { get; set; }

    public bool Tun { get; set; }

    public bool SystemProxy { get; set; } = true;

    /// <summary>Windows uses the proxy of the app. Still true at the start when the app was killed.</summary>
    public bool ProxyIsSet { get; set; }

    /// <summary>The last answer of the API, readable for this user of Windows only.</summary>
    public string? Account { get; set; }

    private string _file = "";

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoodPing VPN");

    public static Settings Load(string folder)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "settings.json");
        Settings? settings = null;
        try
        {
            settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // The first start, or a damaged file: from the beginning.
        }
        settings ??= new Settings();
        settings._file = file;
        return settings;
    }

    public void Save()
    {
        lock (this)
        {
            try
            {
                var next = _file + ".new";
                File.WriteAllText(next, JsonSerializer.Serialize(this));
                File.Move(next, _file, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine(e);
            }
        }
    }

    public ApiAnswer? LoadAccount()
    {
        if (Account is null)
        {
            return null;
        }
        try
        {
            var data = Convert.FromBase64String(Account);
            if (OperatingSystem.IsWindows())
            {
                data = ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
            }
            var answer = JsonSerializer.Deserialize<ApiAnswer>(data);
            _ = answer?.ToAccount();
            return answer;
        }
        catch (Exception e)
        {
            Trace.WriteLine(e);
            return null;
        }
    }

    public void SaveAccount(ApiAnswer? answer)
    {
        if (answer is null)
        {
            Account = null;
        }
        else
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(answer);
            if (OperatingSystem.IsWindows())
            {
                data = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
            }
            Account = Convert.ToBase64String(data);
        }
        Save();
    }
}
