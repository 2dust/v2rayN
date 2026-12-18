using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;

namespace v2rayN.WebAPI.Services;

internal static class CoreListenerOwner
{
    // A successful loopback connection alone can belong to a competing process.
    // Inspect both families because a dual-stack wildcard also accepts IPv4.
    internal static bool Matches(int port, int[] processIds)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsMatches(port, processIds, ipv6: false) || WindowsMatches(port, processIds, ipv6: true);
        }
        if (!OperatingSystem.IsLinux())
        {
            // Keep the existing process and TCP checks on other platforms.
            return true;
        }

        try
        {
            var portHex = port.ToString("X4");
            var sockets = new HashSet<string>();
            foreach (var table in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
            {
                if (!File.Exists(table))
                {
                    continue;
                }
                foreach (var line in File.ReadLines(table))
                {
                    var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length < 10 || fields[3] != "0A")
                    {
                        continue;
                    }
                    var endpoint = fields[1].Split(':');
                    // /proc stores each address word in host byte order. Match loopback and wildcard binds.
                    if (endpoint.Length == 2 && endpoint[1] == portHex
                        && endpoint[0] is "0100007F" or "00000000" or "00000000000000000000000000000000" or "0000000000000000FFFF00000100007F")
                    {
                        sockets.Add($"socket:[{fields[9]}]");
                    }
                }
            }
            return processIds.Any(pid => Directory.EnumerateFiles($"/proc/{pid}/fd")
                .Any(path => new FileInfo(path).LinkTarget is string target && sockets.Contains(target)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool WindowsMatches(int port, int[] processIds, bool ipv6)
    {
        const int ownerPidListener = 3;
        var family = ipv6 ? 23 : 2;
        var size = 0;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var table = new byte[size];
            var result = GetExtendedTcpTable(table, ref size, false, family, ownerPidListener, 0);
            if (result == 122) // ERROR_INSUFFICIENT_BUFFER, including concurrent table growth
            {
                continue;
            }
            if (result != 0 || size < sizeof(int))
            {
                return false;
            }
            // MIB_TCPROW_OWNER_PID and MIB_TCP6ROW_OWNER_PID use network byte order for ports.
            var rowSize = ipv6 ? 56 : 24;
            var count = BitConverter.ToInt32(table);
            for (var index = 0; index < count; index++)
            {
                var row = table.AsSpan(sizeof(int) + index * rowSize, rowSize);
                var address = new IPAddress(ipv6 ? row[..16] : row[4..8]);
                if (address.IsIPv4MappedToIPv6)
                {
                    address = address.MapToIPv4();
                }
                if (BinaryPrimitives.ReadUInt16BigEndian(row[(ipv6 ? 20 : 8)..]) == port
                    && (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
                        || address.Equals(IPAddress.Loopback))
                    && processIds.Contains(BitConverter.ToInt32(row[^4..])))
                {
                    return true;
                }
            }
            break;
        }
        return false;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedTcpTable([Out] byte[] table, ref int size, bool sort, int family, int tableClass, int reserved);
}
