using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace ServiceLib.Services;

/// <summary>Protect an automatically routed TUN during route changes and while it is active.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTunGuard : SafeHandleZeroOrMinusOneIsInvalid
{
    internal WindowsTunGuard() : base(true)
    {
    }

    public static WindowsTunGuard? TryCreateStartup() => TryCreate(engine => engine.BlockUplinks());

    public static WindowsTunGuard? TryCreateActive(NetworkInterface tun, List<string> corePaths, TunModeItem mode) =>
        TryCreate(engine => engine.ProtectConnections(tun, corePaths, mode));

    private static WindowsTunGuard? TryCreate(Action<WindowsTunGuard> install)
    {
        // WFP removes a dynamic session's filters on close, including process exit.
        var session = new FWPM_SESSION0 { flags = 1 }; // FWPM_SESSION_FLAG_DYNAMIC
        WindowsTunGuard? engine = null;
        try
        {
            Check(FwpmEngineOpen0(0, 10, 0, in session, out engine)); // RPC_C_AUTHN_WINNT
            install(engine);
            return engine;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(WindowsTunGuard), ex);
        }
        engine?.Dispose();
        return null;
    }

    private static void Check(uint error)
    {
        if (error != 0)
        {
            throw new Win32Exception(unchecked((int)error), $"TUN WFP: 0x{error:X8}");
        }
    }

    internal static bool HasRoutes(NetworkInterface tun, CoreConfigContext context)
    {
        // Windows assigns the address before it installs the split routes. These lookups send no packets.
        var properties = tun.GetIPProperties();
        var mode = context.AppConfig.TunModeItem;
        var index = properties.GetIPv4Properties().Index;
        return RoutesViaTun("64.0.0.1", index) && RoutesViaTun("192.0.2.1", index)
            && (!context.RouteIPv6
                || RoutesViaTun("2001:db8::1", properties.GetIPv6Properties().Index));

        bool RoutesViaTun(string destination, int interfaceIndex)
        {
            var ip = IPAddress.Parse(destination);
            if (mode.RouteExcludeAddress?.Any(cidr => IPNetwork2.TryParse(cidr, out var net) && net.Contains(ip)) == true)
            {
                return true;
            }
            var address = new IPEndPoint(ip, 0).Serialize();
            return GetBestInterfaceEx(address.Buffer.ToArray(), out var best) == 0 && best == interfaceIndex;
        }
    }

    [DllImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetBestInterfaceEx(byte[] destination, out uint index);

    private const uint Block = 0x1001, Permit = 0x1002;
    private static readonly Guid InterfaceType = new("daf8cd14-e09e-4c93-a5ae-c5c13b73ffca");
    private static readonly Guid LocalInterface = new("4cd62a49-59c3-4969-b7f3-bda5d32890a4");
    private static readonly Guid AppId = new("d78e1e87-8644-4ea5-9437-d809ecefc971");
    private static readonly Guid RemoteAddress = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    private static readonly Guid RemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b");
    private static readonly Guid ConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid ConnectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");

    private void BlockUplinks()
    {
        // The helper must still be able to reach the main core's loopback SOCKS port.
        var condition = new FWPM_FILTER_CONDITION0
        {
            fieldKey = InterfaceType,
            matchType = 10, // FWP_MATCH_NOT_EQUAL
            conditionValue = new() { type = 3, value = (nuint)NetworkInterfaceType.Loopback }, // FWP_UINT32
        };
        var universal = new Guid("eebecc03-ced4-4380-819a-2734397b2b74"); // FWPM_SUBLAYER_UNIVERSAL
        // FWPM_LAYER_OUTBOUND_IPPACKET_V4 / V6 also cover sockets opened before the restart.
        AddFilter(new("1e5c9fae-8a84-4135-a331-950b54229ecd"), universal, Block, 0, condition);
        AddFilter(new("a3b3ab6b-3564-488c-9117-f34e82142763"), universal, Block, 0, condition);
    }

    private void ProtectConnections(NetworkInterface tun, List<string> corePaths, TunModeItem mode)
    {
        // A private sublayer keeps our soft permits from overriding other applications' blocks.
        var sub = new FWPM_SUBLAYER0 { key = Guid.NewGuid(), name = "v2rayN TUN" };
        Check(FwpmSubLayerAdd0(this, in sub, 0));
        Check(ConvertInterfaceIndexToLuid(tun.GetIPProperties().GetIPv4Properties().Index, out var luid));

        void Both(Guid field, uint type, nuint value, uint action = Permit, byte weight = 3)
        {
            var condition = new FWPM_FILTER_CONDITION0 { fieldKey = field, conditionValue = new() { type = type, value = value } };
            AddFilter(ConnectV4, sub.key, action, weight, condition);
            AddFilter(ConnectV6, sub.key, action, weight, condition);
        }

        Both(InterfaceType, 3, (nuint)NetworkInterfaceType.Loopback);
        var pinned = GCHandle.Alloc(luid, GCHandleType.Pinned);
        try
        {
            Both(LocalInterface, 4, (nuint)pinned.AddrOfPinnedObject()); // FWP_UINT64
        }
        finally
        {
            pinned.Free();
        }
        foreach (var path in corePaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Check(FwpmGetAppIdFromFileName0(path, out var id));
            try
            {
                Both(AppId, 12, (nuint)id); // FWP_BYTE_BLOB_TYPE
            }
            finally
            {
                FwpmFreeMemory0(ref id);
            }
        }

        // Higher weights win. Explicit exclusions precede DNS blocking, ordinary LAN access does not.
        foreach (var cidr in mode.RouteExcludeAddress ?? [])
        {
            AllowNetwork(sub.key, IPAddress.TryParse(cidr, out var host)
                ? new IPNetwork2(host, (byte)(host.AddressFamily == AddressFamily.InterNetwork ? 32 : 128))
                : IPNetwork2.Parse(cidr), 3);
        }
        Both(RemotePort, 2, 53, Block, 2);
        Both(RemotePort, 2, 853, Block, 2);
        foreach (var cidr in new[] { "169.254.0.0/16", "224.0.0.0/4", "255.255.255.255/32", "fe80::/10", "ff00::/8" })
        {
            AllowNetwork(sub.key, IPNetwork2.Parse(cidr), 1);
        }
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n =>
            n.OperationalStatus == OperationalStatus.Up && n.Id != tun.Id && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            foreach (var address in nic.GetIPProperties().UnicastAddresses.Where(a => a.PrefixLength > 0))
            {
                AllowNetwork(sub.key, new IPNetwork2(address.Address, (byte)address.PrefixLength), 1);
            }
        }
        AddFilter(ConnectV4, sub.key, Block, 0);
        AddFilter(ConnectV6, sub.key, Block, 0);
    }

    private void AllowNetwork(Guid subLayer, IPNetwork2 network, byte weight)
    {
        // FWP_V4_ADDR_AND_MASK stores host-order integers. FWP_V6_ADDR_AND_MASK uses network-order bytes.
        var v4 = network.AddressFamily == AddressFamily.InterNetwork;
        var bytes = network.Network.GetAddressBytes();
        var pinned = GCHandle.Alloc(v4
            ? new uint[] { BinaryPrimitives.ReadUInt32BigEndian(bytes), BinaryPrimitives.ReadUInt32BigEndian(network.Netmask.GetAddressBytes()) }
            : (byte[])[.. bytes, network.Cidr], GCHandleType.Pinned);
        try
        {
            AddFilter(v4 ? ConnectV4 : ConnectV6, subLayer, Permit, weight, new()
            {
                fieldKey = RemoteAddress,
                conditionValue = new() { type = v4 ? 0x100u : 0x101u, value = (nuint)pinned.AddrOfPinnedObject() },
            });
        }
        finally
        {
            pinned.Free();
        }
    }

    private void AddFilter(Guid layer, Guid subLayer, uint action, byte weight, FWPM_FILTER_CONDITION0? condition = null)
    {
        var pinned = condition.HasValue ? GCHandle.Alloc(condition.Value, GCHandleType.Pinned) : default;
        try
        {
            var filter = new FWPM_FILTER0
            {
                name = "v2rayN TUN",
                subLayerKey = subLayer,
                numFilterConditions = pinned.IsAllocated ? 1u : 0u,
                filterCondition = pinned.IsAllocated ? pinned.AddrOfPinnedObject() : 0,
                actionType = action,
                layerKey = layer,
                weight = new() { type = 1, value = weight }, // FWP_UINT8
            };
            Check(FwpmFilterAdd0(this, in filter, 0, 0));
        }
        finally
        {
            if (pinned.IsAllocated)
            {
                pinned.Free();
            }
        }
    }

    protected override bool ReleaseHandle() => FwpmEngineClose0(handle) == 0;

    // Native layouts from fwpmtypes.h. Pointer-sized fields also cover 32-bit Windows.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FWPM_SUBLAYER0
    {
        public Guid key;
        public string name;
        public nint description;
        public uint flags;
        public nint providerKey;
        public uint providerDataSize;
        public nint providerData;
        public ushort weight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FWPM_SESSION0
    {
        public Guid sessionKey;
        public nint name, description;
        public uint flags, txnWaitTimeoutInMSec, processId;
        public nint sid, username;
        public int kernelMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FWPM_FILTER_CONDITION0
    {
        public Guid fieldKey;
        public uint matchType;
        public FWP_VALUE0 conditionValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FWP_VALUE0
    {
        public uint type;
        public nuint value;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FWPM_FILTER0
    {
        public Guid filterKey;
        public string name;
        public nint description;
        public uint flags;
        public nint providerKey;
        public uint providerDataSize;
        public nint providerData;
        public Guid layerKey, subLayerKey;
        public FWP_VALUE0 weight;
        public uint numFilterConditions;
        public nint filterCondition;
        public uint actionType;
        public Guid filterType;
        public ulong contextLow, contextHigh;
        public nint reserved;
        public ulong filterId;
        public FWP_VALUE0 effectiveWeight;
    }

    [DllImport("fwpuclnt.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint FwpmEngineOpen0(nint serverName, uint authnService, nint authIdentity,
        in FWPM_SESSION0 session, out WindowsTunGuard engine);

    [DllImport("fwpuclnt.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint FwpmFilterAdd0(WindowsTunGuard engine, in FWPM_FILTER0 filter, nint sd, nint id);

    [DllImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ConvertInterfaceIndexToLuid(int index, out ulong luid);

    [DllImport("fwpuclnt.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint FwpmSubLayerAdd0(WindowsTunGuard engine, in FWPM_SUBLAYER0 subLayer, nint sd);

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint FwpmGetAppIdFromFileName0(string path, out nint appId);

    [DllImport("fwpuclnt.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void FwpmFreeMemory0(ref nint pointer);

    [DllImport("fwpuclnt.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint FwpmEngineClose0(nint engine);
}
