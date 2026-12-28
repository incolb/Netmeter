using System.IO;
using System.Runtime.InteropServices;

namespace TrafficMonitor.Services.Net;

public enum WinDivertLayer : uint
{
    Network = 0,
    NetworkForward = 1,
    Flow = 2,
    Socket = 3,
    Reflect = 4
}

public enum WinDivertEvent : uint
{
    NetworkPacket = 0,
    FlowEstablished = 1,
    FlowDeleted = 2,
    SocketBind = 3,
    SocketConnect = 4,
    SocketListen = 5,
    SocketAccept = 6,
    SocketClose = 7,
    ReflectOpen = 8,
    ReflectClose = 9
}

[Flags]
public enum WinDivertFlags : ulong
{
    None = 0,
    Sniff = 1,
    Drop = 2,
    RecvOnly = 4,
    SendOnly = 8,
    NoInstall = 16,
    Fragments = 32
}

/// <summary>WinDivert 2.2 WINDIVERT_ADDRESS (aniq 80 bayt).</summary>
[StructLayout(LayoutKind.Explicit, Size = 80)]
public unsafe struct WinDivertAddress
{
    [FieldOffset(0)] public long Timestamp;
    [FieldOffset(8)] public ulong Flags;
    [FieldOffset(16)] public uint NetworkIfIdx;
    [FieldOffset(20)] public uint NetworkSubIfIdx;
    [FieldOffset(16)] public ulong FlowEndpointId;
    [FieldOffset(24)] public ulong FlowParentEndpointId;
    [FieldOffset(32)] public uint FlowProcessId;
    [FieldOffset(36)] public fixed uint FlowLocalAddr[4];
    [FieldOffset(52)] public fixed uint FlowRemoteAddr[4];
    [FieldOffset(68)] public ushort FlowLocalPort;
    [FieldOffset(70)] public ushort FlowRemotePort;
    [FieldOffset(72)] public byte FlowProtocol;

    public WinDivertLayer Layer => (WinDivertLayer)(Flags & 0xFF);
    public WinDivertEvent Event => (WinDivertEvent)((Flags >> 8) & 0xFF);
    public bool Sniffed => ((Flags >> 16) & 1) != 0;
    public bool Outbound
    {
        get => ((Flags >> 17) & 1) != 0;
        set => Flags = value ? (Flags | (1UL << 17)) : (Flags & ~(1UL << 17));
    }
    public bool Loopback => ((Flags >> 18) & 1) != 0;
    public bool IPv6 => ((Flags >> 20) & 1) != 0;
}

/// <summary>WinDivert 2.2 P/Invoke wrapper.</summary>
public static unsafe class WinDivertNative
{
    private const string DllName = "WinDivert.dll";
    private static int _loaded;

    public static bool EnsureLoaded()
    {
        if (Volatile.Read(ref _loaded) == 1) return true;
        try
        {
            string baseDir = AppContext.BaseDirectory;
            string rid = Environment.Is64BitProcess ? "win-x64" : "win-x86";
            string arch = Environment.Is64BitProcess ? "x64" : "x86";
            string[] candidates =
            {
                Path.Combine(baseDir, DllName),
                Path.Combine(baseDir, "runtimes", rid, "native", DllName),
                Path.Combine(baseDir, arch, DllName)
            };
            foreach (string dll in candidates)
            {
                if (File.Exists(dll) && NativeLibrary.TryLoad(dll, out _))
                {
                    Volatile.Write(ref _loaded, 1);
                    return true;
                }
            }
            if (NativeLibrary.TryLoad(DllName, out _))
            {
                Volatile.Write(ref _loaded, 1);
                return true;
            }
        }
        catch { }
        return false;
    }

    [DllImport(DllName, EntryPoint = "WinDivertOpen", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    public static extern IntPtr Open(string filter, WinDivertLayer layer, short priority, WinDivertFlags flags);

    [DllImport(DllName, EntryPoint = "WinDivertRecv", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Recv(IntPtr handle, byte* pPacket, uint packetLen, out uint pRecvLen, out WinDivertAddress pAddr);

    [DllImport(DllName, EntryPoint = "WinDivertSend", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Send(IntPtr handle, byte* pPacket, uint packetLen, out uint pSendLen, ref WinDivertAddress pAddr);

    [DllImport(DllName, EntryPoint = "WinDivertShutdown", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Shutdown(IntPtr handle, uint how);

    [DllImport(DllName, EntryPoint = "WinDivertClose", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Close(IntPtr handle);

    [DllImport(DllName, EntryPoint = "WinDivertHelperCalcChecksums", CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CalcChecksums(byte* pPacket, uint packetLen, ref WinDivertAddress pAddr, ulong flags);
}
