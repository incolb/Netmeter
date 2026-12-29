using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

namespace TrafficMonitor.Services.Net;

public sealed record ActiveConnection(
    string Protocol,
    string ProcessName,
    int Pid,
    string LocalAddress,
    int LocalPort,
    string RemoteAddress,
    int RemotePort,
    string State,
    uint RawLocalAddr = 0,
    uint RawLocalPort = 0,
    uint RawRemoteAddr = 0,
    uint RawRemotePort = 0);

/// <summary>iphlpapi.dll orqali faol TCP/UDP (IPv4/IPv6) ulanishlarni o'qiydi va TCP ulanishni yopa oladi.</summary>
public static class ActiveConnectionsService
{
    private const int AF_INET = 2;
    private const int AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;
    private const int UDP_TABLE_OWNER_PID = 1;
    private const uint MIB_TCP_STATE_DELETE_TCB = 12;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr pUdpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint SetTcpEntry(ref MibTcpRow pTcpRow);

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRow
    {
        public uint dwState;
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwRemoteAddr;
        public uint dwRemotePort;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint dwState;
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwRemoteAddr;
        public uint dwRemotePort;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] ucLocalAddr;
        public uint dwLocalScopeId;
        public uint dwLocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] ucRemoteAddr;
        public uint dwRemoteScopeId;
        public uint dwRemotePort;
        public uint dwState;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibUdpRowOwnerPid
    {
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibUdp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] ucLocalAddr;
        public uint dwLocalScopeId;
        public uint dwLocalPort;
        public uint dwOwningPid;
    }

    public static List<ActiveConnection> GetActiveConnections()
    {
        var list = new List<ActiveConnection>();
        var pidCache = new Dictionary<int, string>();

        string Resolve(int pid)
        {
            if (pid == 0) return "System Idle";
            if (pid == 4) return "System";
            if (pidCache.TryGetValue(pid, out var name)) return name;
            try
            {
                using var p = Process.GetProcessById(pid);
                name = p.ProcessName;
            }
            catch { name = $"PID {pid}"; }
            pidCache[pid] = name;
            return name;
        }

        ReadTcp4(list, Resolve);
        ReadTcp6(list, Resolve);
        ReadUdp4(list, Resolve);
        ReadUdp6(list, Resolve);
        return list;
    }

    public static bool CloseTcpConnection(ActiveConnection c)
    {
        if (c.Protocol != "TCP") return false;
        var row = new MibTcpRow
        {
            dwState = MIB_TCP_STATE_DELETE_TCB,
            dwLocalAddr = c.RawLocalAddr,
            dwLocalPort = c.RawLocalPort,
            dwRemoteAddr = c.RawRemoteAddr,
            dwRemotePort = c.RawRemotePort
        };
        return SetTcpEntry(ref row) == 0;
    }

    /// <summary>Bloklangan ilovaning barcha ochiq IPv4 TCP ulanishlarini darhol (DELETE_TCB) uzadi.</summary>
    public static int CloseTcpConnectionsForApp(string appName)
    {
        string target = PacketShaper.NormalizeAppKey(appName);
        if (string.IsNullOrEmpty(target) || PacketShaper.ProtectedProcesses.Contains(target)) return 0;
        int closed = 0;
        try
        {
            foreach (var c in GetActiveConnections())
            {
                if (c.Protocol != "TCP") continue;
                if (c.State is "LISTEN" or "CLOSED") continue;
                if (!string.Equals(PacketShaper.NormalizeAppKey(c.ProcessName), target, StringComparison.OrdinalIgnoreCase)) continue;
                if (CloseTcpConnection(c)) closed++;
            }
        }
        catch { }
        return closed;
    }

    private static int PortFromNet(uint netPort) => ((int)(netPort & 0xFF) << 8) | ((int)(netPort >> 8) & 0xFF);

    private static string TcpStateName(uint s) => s switch
    {
        1 => "CLOSED",
        2 => "LISTEN",
        3 => "SYN_SENT",
        4 => "SYN_RCVD",
        5 => "ESTABLISHED",
        6 => "FIN_WAIT1",
        7 => "FIN_WAIT2",
        8 => "CLOSE_WAIT",
        9 => "CLOSING",
        10 => "LAST_ACK",
        11 => "TIME_WAIT",
        12 => "DELETE_TCB",
        _ => s.ToString()
    };

    private static void ReadTcp4(List<ActiveConnection> list, Func<int, string> resolve)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, true, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
        if (size <= 0) return;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, true, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
            for (int i = 0; i < count; i++)
            {
                var r = Marshal.PtrToStructure<MibTcpRowOwnerPid>(rowPtr + i * rowSize);
                int pid = (int)r.dwOwningPid;
                list.Add(new ActiveConnection(
                    "TCP", resolve(pid), pid,
                    new IPAddress(r.dwLocalAddr).ToString(), PortFromNet(r.dwLocalPort),
                    new IPAddress(r.dwRemoteAddr).ToString(), PortFromNet(r.dwRemotePort),
                    TcpStateName(r.dwState),
                    r.dwLocalAddr, r.dwLocalPort, r.dwRemoteAddr, r.dwRemotePort));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void ReadTcp6(List<ActiveConnection> list, Func<int, string> resolve)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, true, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0);
        if (size <= 0) return;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, true, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = Marshal.SizeOf<MibTcp6RowOwnerPid>();
            for (int i = 0; i < count; i++)
            {
                var r = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(rowPtr + i * rowSize);
                int pid = (int)r.dwOwningPid;
                list.Add(new ActiveConnection(
                    "TCPv6", resolve(pid), pid,
                    new IPAddress(r.ucLocalAddr).ToString(), PortFromNet(r.dwLocalPort),
                    new IPAddress(r.ucRemoteAddr).ToString(), PortFromNet(r.dwRemotePort),
                    TcpStateName(r.dwState)));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void ReadUdp4(List<ActiveConnection> list, Func<int, string> resolve)
    {
        int size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, true, AF_INET, UDP_TABLE_OWNER_PID, 0);
        if (size <= 0) return;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buf, ref size, true, AF_INET, UDP_TABLE_OWNER_PID, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = Marshal.SizeOf<MibUdpRowOwnerPid>();
            for (int i = 0; i < count; i++)
            {
                var r = Marshal.PtrToStructure<MibUdpRowOwnerPid>(rowPtr + i * rowSize);
                int pid = (int)r.dwOwningPid;
                list.Add(new ActiveConnection(
                    "UDP", resolve(pid), pid,
                    new IPAddress(r.dwLocalAddr).ToString(), PortFromNet(r.dwLocalPort),
                    "*", 0, "OPEN"));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void ReadUdp6(List<ActiveConnection> list, Func<int, string> resolve)
    {
        int size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, true, AF_INET6, UDP_TABLE_OWNER_PID, 0);
        if (size <= 0) return;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buf, ref size, true, AF_INET6, UDP_TABLE_OWNER_PID, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = Marshal.SizeOf<MibUdp6RowOwnerPid>();
            for (int i = 0; i < count; i++)
            {
                var r = Marshal.PtrToStructure<MibUdp6RowOwnerPid>(rowPtr + i * rowSize);
                int pid = (int)r.dwOwningPid;
                list.Add(new ActiveConnection(
                    "UDPv6", resolve(pid), pid,
                    new IPAddress(r.ucLocalAddr).ToString(), PortFromNet(r.dwLocalPort),
                    "*", 0, "OPEN"));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
