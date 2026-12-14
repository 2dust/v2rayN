using Microsoft.Win32;
using System.Runtime.Versioning;

namespace ServiceLib.Tests.Handler;

// WinINet uses the connection name as the value name under HKCU\...\Internet Settings\Connections. For a
// non-ASCII name it stores the UTF-8 bytes interpreted with the ANSI code page, so the settings end up under a
// mojibake value name and WinHTTP/Chrome never read them. ProxySettingWindows copies the blob back to the real
// connection name; these tests cover the selection logic it uses.
public class ProxySettingWindowsTests
{
    private static readonly MethodInfo _selectMethod = typeof(ProxySettingWindows).GetMethod(
        "SelectWrittenConnectionName", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo _ensureMethod = typeof(ProxySettingWindows).GetMethod(
        "EnsureConnectionNameWritten",
        BindingFlags.Static | BindingFlags.NonPublic,
        [typeof(string), typeof(Dictionary<string, byte[]>), typeof(RegistryKey)])!;

    [Test]
    public async Task SelectWrittenConnectionName_UnchangedValues_ReturnsNull()
    {
        var before = new Dictionary<string, byte[]> { ["鐢典俊"] = Blob(1) };
        var after = new Dictionary<string, byte[]> { ["鐢典俊"] = Blob(1) };

        await Select(before, after).Should().BeNull();
    }

    [Test]
    public async Task SelectWrittenConnectionName_NewMojibakeValue_ReturnsThatName()
    {
        var before = new Dictionary<string, byte[]>();
        var after = new Dictionary<string, byte[]> { ["鐢典俊"] = Blob(1) };

        await Select(before, after).Should().BeEqualTo("鐢典俊");
    }

    [Test]
    public async Task SelectWrittenConnectionName_RewrittenValue_ReturnsThatName()
    {
        var before = new Dictionary<string, byte[]> { ["鐢典俊"] = Blob(1) };
        var after = new Dictionary<string, byte[]> { ["鐢典俊"] = Blob(2) };

        await Select(before, after).Should().BeEqualTo("鐢典俊");
    }

    [Test]
    public async Task SelectWrittenConnectionName_TwoChanges_ReturnsNull()
    {
        var before = new Dictionary<string, byte[]>();
        var after = new Dictionary<string, byte[]> { ["鐢典俊"] = Blob(1), ["NetLan"] = Blob(2) };

        await Select(before, after).Should().BeNull();
    }

    [Test]
    public async Task EnsureConnectionNameWritten_MojibakeName_CopiesValueToConnectionName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var scope = new TestRegistryKey();
        scope.Key.SetValue("鐢典俊", Blob(7), RegistryValueKind.Binary);

        Ensure(scope.Key, "电信", []);

        var repaired = scope.Key.GetValue("电信") as byte[];
        await repaired.Should().NotBeNull();
        await repaired!.SequenceEqual(Blob(7)).Should().BeTrue();
    }

    [Test]
    public async Task EnsureConnectionNameWritten_AsciiName_LeavesValuesUntouched()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var scope = new TestRegistryKey();
        scope.Key.SetValue("TestLan", Blob(3), RegistryValueKind.Binary);

        Ensure(scope.Key, "TestLan", []);

        var names = scope.Key.GetValueNames();
        await names.Should().HaveCount(1);
        await names[0].Should().BeEqualTo("TestLan");
    }

    [Test]
    public async Task EnsureConnectionNameWritten_NothingWritten_CreatesNothing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var scope = new TestRegistryKey();

        Ensure(scope.Key, "电信", []);

        await scope.Key.GetValueNames().Should().HaveCount(0);
    }

    [Test]
    public async Task EnsureConnectionNameWritten_ReservedValues_AreNotUsedAsSource()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var scope = new TestRegistryKey();
        scope.Key.SetValue("DefaultConnectionSettings", Blob(5), RegistryValueKind.Binary);

        Ensure(scope.Key, "电信", []);

        await (scope.Key.GetValue("电信") is null).Should().BeTrue();
    }

    private static object? Select(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after)
    {
        return _selectMethod.Invoke(null, [before, after]);
    }

    private static void Ensure(RegistryKey key, string connectionName, Dictionary<string, byte[]> before)
    {
        _ensureMethod.Invoke(null, [connectionName, before, key]);
    }

    private static byte[] Blob(byte marker)
    {
        return [0x46, 0x00, 0x00, 0x00, marker, 0x00, 0x00, 0x00];
    }

    [SupportedOSPlatform("windows")]
    private sealed class TestRegistryKey : IDisposable
    {
        private readonly string _path;

        public TestRegistryKey()
        {
            _path = $@"Software\v2rayN.Tests\{Guid.NewGuid():N}";
            Key = Registry.CurrentUser.CreateSubKey(_path, true)!;
        }

        public RegistryKey Key { get; }

        public void Dispose()
        {
            Key.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(_path, false);
        }
    }
}
