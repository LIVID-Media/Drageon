using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Drageon.Infrastructure;

public static class PortDiagnostics
{
    // Match Drageon's IPv4 bind checks. Query the Windows listener table only on failure.
    public static bool Available(int port, bool loopback)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            ExclusiveAddressUse = true
        };
        try
        {
            socket.Bind(new IPEndPoint(loopback ? IPAddress.Loopback : IPAddress.Any, port));
            return true;
        }
        catch (SocketException) { return false; }
    }

    public static int Suggest(bool loopback, ISet<int> excluded)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Bind(new IPEndPoint(loopback ? IPAddress.Loopback : IPAddress.Any, 0));
            var port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            if (excluded.Add(port)) return port;
        }
        return 0;
    }

    public static string Owner(int port, bool loopback = false)
    {
        if (!OperatingSystem.IsWindows()) return "";
        int size = 0;
        const int insufficientBuffer = 122;
        const int ipv4 = 2, ownerPidListener = 3;
        // MIB_TCPROW_OWNER_PID has six DWORD fields. Ports use network byte order.
        byte[]? table = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var code = GetExtendedTcpTable(table, ref size, false, ipv4, ownerPidListener, 0);
            if (code == insufficientBuffer) { table = new byte[size]; continue; }
            if (code != 0 || table is null || table.Length < 4) return "";
            int count = BitConverter.ToInt32(table);
            for (int offset = 4; count-- > 0 && offset <= table.Length - 24; offset += 24)
            {
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(offset + 8)) != port) continue;
                var address = BitConverter.ToUInt32(table, offset + 4);
                if (loopback && address != 0 && address != 0x0100007f) continue;
                int pid = BitConverter.ToInt32(table, offset + 20);
                try
                {
                    using var process = Process.GetProcessById(pid);
                    return $" · {process.ProcessName}.exe (PID {pid})";
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    return $" · PID {pid}";
                }
            }
            break;
        }
        return "";
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedTcpTable([Out] byte[]? table, ref int size, bool sort, int family, int tableClass, int reserved);
}
