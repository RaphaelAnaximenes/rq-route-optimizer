using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RQ.Core;

namespace RQ.Windows;

/// <summary>Chamadas do Windows usadas só para leitura (exceto a prioridade opcional do jogo).</summary>
static partial class Native
{
    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetExtendedTcpTable(byte* table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);

    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetBestRoute2(void* luid, uint index, void* source, byte* destination, uint sortOptions, byte* route, byte* bestSource);

    const int AfInet = 2, AfInet6 = 23, OwnerPidAll = 5, SockaddrInetSize = 28;
    const uint InsufficientBuffer = 122;

    public static unsafe List<TcpConnectionRow> TcpTable(bool v6)
    {
        var family = v6 ? AfInet6 : AfInet;
        var size = 0;
        uint code = GetExtendedTcpTable(null, ref size, false, family, OwnerPidAll, 0);
        for (var attempt = 0; attempt < 5 && code == InsufficientBuffer; attempt++)
        {
            size += 4096; // a tabela pode crescer entre as duas chamadas
            var buffer = new byte[size];
            fixed (byte* p = buffer) code = GetExtendedTcpTable(p, ref size, false, family, OwnerPidAll, 0);
            if (code == 0) return ParseTcp(buffer, v6);
        }
        if (code != 0) throw new System.ComponentModel.Win32Exception((int)code);
        return [];
    }

    internal static List<TcpConnectionRow> ParseTcp(ReadOnlySpan<byte> b, bool v6)
    {
        var count = BinaryPrimitives.ReadInt32LittleEndian(b);
        var rowSize = v6 ? 56 : 24;
        var rows = new List<TcpConnectionRow>(count);
        for (var i = 0; i < count; i++)
        {
            var r = b.Slice(4 + i * rowSize, rowSize);
            // Portas vêm em ordem de rede nos dois primeiros bytes.
            static int Port(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt16BigEndian(s);
            static int Int(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadInt32LittleEndian(s);
            rows.Add(v6
                ? new(Int(r[52..]), new(new IPAddress(r[..16], (uint)Int(r[16..])), Port(r[20..])), new(new IPAddress(r.Slice(24, 16), (uint)Int(r[40..])), Port(r[44..])), State(Int(r[48..])))
                : new(Int(r[20..]), new(new IPAddress(r.Slice(4, 4)), Port(r[8..])), new(new IPAddress(r.Slice(12, 4)), Port(r[16..])), State(Int(r))));
        }
        return rows;
        static TcpState State(int v) => v is >= 1 and <= 12 ? (TcpState)v : TcpState.Unknown;
    }

    public static unsafe RouteInfo BestRoute(IPAddress destination)
    {
        // MIB_IPFORWARD_ROW2 = 104 bytes; SOCKADDR_INET = 28 bytes.
        byte* dest = stackalloc byte[SockaddrInetSize], row = stackalloc byte[104], src = stackalloc byte[SockaddrInetSize];
        new Span<byte>(dest, SockaddrInetSize).Clear();
        new Span<byte>(row, 104).Clear();
        new Span<byte>(src, SockaddrInetSize).Clear();
        WriteSockaddr(new Span<byte>(dest, SockaddrInetSize), destination);
        var code = GetBestRoute2(null, 0, null, dest, 0, row, src);
        if (code != 0) throw new System.ComponentModel.Win32Exception((int)code);
        var r = new ReadOnlySpan<byte>(row, 104);
        return new RouteInfo(destination.ToString(),
            BinaryPrimitives.ReadUInt32LittleEndian(r[8..]),
            $"{ReadSockaddr(r.Slice(12, 28))}/{r[40]}",
            ReadSockaddr(r.Slice(44, 28)).ToString(),
            ReadSockaddr(new ReadOnlySpan<byte>(src, SockaddrInetSize)).ToString(),
            BinaryPrimitives.ReadUInt32LittleEndian(r[84..]));
    }

    static void WriteSockaddr(Span<byte> s, IPAddress ip)
    {
        var v6 = ip.AddressFamily == AddressFamily.InterNetworkV6;
        BinaryPrimitives.WriteUInt16LittleEndian(s, (ushort)(v6 ? AfInet6 : AfInet));
        ip.TryWriteBytes(s[(v6 ? 8 : 4)..], out _);
        if (v6) BinaryPrimitives.WriteUInt32LittleEndian(s[24..], (uint)ip.ScopeId);
    }

    static IPAddress ReadSockaddr(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt16LittleEndian(s) switch
    {
        AfInet => new IPAddress(s.Slice(4, 4)),
        AfInet6 => new IPAddress(s.Slice(8, 16)),
        _ => IPAddress.Any
    };

    // ---- processos ----
    const uint QueryLimited = 0x1000, SetInformation = 0x0200;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint h, uint flags, [Out] char[] name, ref uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint h, out long creation, out long exit, out long kernel, out long user);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(nint h, out uint code);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetPriorityClass(nint h);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPriorityClass(nint h, uint c);

    /// <summary>Lê caminho e início com o menor acesso possível. Processos protegidos devolvem null.</summary>
    public static (string? Path, long? StartTicks) ProcessIdentity(int pid)
    {
        var h = OpenProcess(QueryLimited, false, pid);
        if (h == 0) return (null, null);
        try
        {
            var buffer = new char[32768];
            var n = (uint)buffer.Length;
            var path = QueryFullProcessImageName(h, 0, buffer, ref n) ? new string(buffer, 0, (int)n) : null;
            long? start = GetProcessTimes(h, out var c, out _, out _, out _) ? DateTime.FromFileTimeUtc(c).Ticks : null;
            return (path, start);
        }
        finally { CloseHandle(h); }
    }

    const uint StillActive = 259;

    /// <summary>Null se o processo com esse PID e esse início não existe mais.</summary>
    public static uint? ReadPriority(int pid, long startTicks) => WithProcess(pid, startTicks, QueryLimited, h =>
        GetPriorityClass(h) is var p && p != 0 ? p : throw new System.ComponentModel.Win32Exception());

    public static void WritePriority(int pid, long startTicks, uint value)
    {
        if (WithProcess(pid, startTicks, QueryLimited | SetInformation, h =>
                SetPriorityClass(h, value) ? 1u : throw new System.ComponentModel.Win32Exception()) is null)
            throw new InvalidOperationException("O processo já terminou.");
    }

    static uint? WithProcess(int pid, long startTicks, uint access, Func<nint, uint> action)
    {
        var h = OpenProcess(access, false, pid);
        if (h == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == 87) return null; // PID inexistente
            throw new System.ComponentModel.Win32Exception(error);
        }
        try
        {
            if (!GetProcessTimes(h, out var c, out _, out _, out _) || DateTime.FromFileTimeUtc(c).Ticks != startTicks) return null;
            if (GetExitCodeProcess(h, out var code) && code != StillActive) return null;
            return action(h);
        }
        finally { CloseHandle(h); }
    }

    // ---- assinatura digital ----
    [StructLayout(LayoutKind.Sequential)]
    unsafe struct FileInfo_ { public uint Size; public char* Path; public nint File; public nint Subject; }
    [StructLayout(LayoutKind.Sequential)]
    unsafe struct TrustData
    {
        public uint Size; public nint Policy, Sip; public uint Ui, Revocation, Union; public FileInfo_* File;
        public uint StateAction; public nint State; public char* Url; public uint Flags, UiContext; public nint SignatureSettings;
    }
    [LibraryImport("wintrust.dll")]
    private static unsafe partial int WinVerifyTrust(nint window, Guid* action, TrustData* data);

    /// <summary>Valida a assinatura Authenticode embutida, sem acesso à rede.</summary>
    public static bool HasValidSignature(string path) => VerifySignature(path) == 0;

    internal static unsafe int VerifySignature(string path)
    {
        fixed (char* p = path)
        {
            var file = new FileInfo_ { Size = (uint)sizeof(FileInfo_), Path = p };
            var data = new TrustData
            {
                Size = (uint)sizeof(TrustData), Ui = 2, Revocation = 0, Union = 1, File = &file, StateAction = 1,
                Flags = 0x1000 /* só cache local */ | 0x10 /* sem revogação */
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var result = WinVerifyTrust(-1, &action, &data);
            data.StateAction = 2;
            WinVerifyTrust(-1, &action, &data);
            return result;
        }
    }
}
