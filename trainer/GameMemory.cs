using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BlackSoulsTrainer;

/// <summary>
/// 游戏进程的只读/读写访问封装。
/// 目标为 32 位 RPG Maker VX Ace (RGSS3) 进程，数值使用 Ruby Fixnum 编码：raw = (value &lt;&lt; 1) | 1。
/// </summary>
public sealed class GameMemory : IDisposable, IGameMemory
{
    private const uint MemCommit = 0x1000;
    private const uint MemPrivate = 0x20000;
    private const uint MemImage = 0x1000000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, ref int value, IntPtr size, out IntPtr written);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    private static extern bool ReadInt32(IntPtr h, IntPtr addr, out int value, IntPtr size, out IntPtr read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int VirtualQueryEx(IntPtr h, IntPtr addr, out Mbi mbi, IntPtr len);

    [StructLayout(LayoutKind.Sequential)]
    private struct Mbi
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    public IntPtr Handle { get; private set; }
    public CancellationToken Cancellation { get; set; }
    public string? GameDirectory { get; private set; }
    internal long ModuleBase { get; private set; }
    internal bool CanWrite { get; private set; } = true;
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr handle, out uint exitCode);
    public bool IsAlive => IsOpen && GetExitCodeProcess(Handle, out uint code) && code == 259;
    public bool IsOpen => Handle != IntPtr.Zero;

    private GameMemory(IntPtr handle) => Handle = handle;

    /// <summary>
    /// 尝试附加到正在运行的 RGSS 游戏进程。
    /// 未找到时返回 null（因此返回类型带 ?）。
    /// </summary>
    internal const int MinFixnum = -1_073_741_824, MaxFixnum = 1_073_741_823;

    public static GameMemory? TryAttach(int? processId = null)
    {
        var processes = Process.GetProcessesByName("Game");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (processId is int id && process.Id != id) continue;
                    string? directory = Path.GetDirectoryName(process.MainModule?.FileName);
                    if (directory is null || !IsFirstGame(directory)) continue;
                    var module = process.Modules.Cast<ProcessModule>().FirstOrDefault(m =>
                        m.ModuleName.Equals("RGSS300.dll", StringComparison.OrdinalIgnoreCase) ||
                        m.ModuleName.Equals("RGSS301.dll", StringComparison.OrdinalIgnoreCase));
                    if (module is null) continue;

                    long moduleBase = RgssRuntime.FindModuleBase(module);
                    const uint readAccess = 0x0010 | 0x0400;
                    const uint writeAccess = 0x0008 | 0x0020;
                    var handle = moduleBase != 0 ? OpenProcess(readAccess | writeAccess, false, process.Id) : IntPtr.Zero;
                    bool canWrite = handle != IntPtr.Zero;
                    if (!canWrite) handle = OpenProcess(readAccess, false, process.Id);
                    if (handle != IntPtr.Zero)
                        return new GameMemory(handle) { GameDirectory = directory, ModuleBase = moduleBase, CanWrite = canWrite };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    ErrorLog.Write("连接 BLACK SOULS", ex);
                }
            }
            return null;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal static bool IsFirstGame(string directory)
    {
        string ini = Path.Combine(directory, "Game.ini");
        if (!File.Exists(ini)) return false;
        return File.ReadLines(ini).Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
            .Any(parts => parts.Length == 2 && parts[0].Equals("Title", StringComparison.OrdinalIgnoreCase) &&
                parts[1].Equals("BLACK SOULS", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 校验地址是否在 32 位进程的合法用户空间内。
    /// 目标进程是 x86，地址必须落在 0x10000 ~ 0x7FFFFFFF；
    /// 超出范围的 Int64 强转 IntPtr 会静默截断，导致读写到错误位置。
    /// </summary>
    private static bool IsValidAddress(Int64 address)
        => address >= 0x0001_0000 && address <= 0x7FFF_FFFF;

    public bool TryRead(Int64 address, int length, out byte[] buffer)
    {
        Cancellation.ThrowIfCancellationRequested();
        buffer = Array.Empty<byte>();
        if (!IsOpen) return false;
        if (length <= 0 || !IsValidAddress(address)) return false;
        if (!IsValidAddress(address + length - 1)) return false;

        buffer = new byte[length];
        return ReadProcessMemory(Handle, (IntPtr)address, buffer, (IntPtr)length, out var got)
               && got.ToInt64() == length;
    }


    public int? ReadRawInt32(Int64 address)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (!IsOpen || !IsValidAddress(address) || !IsValidAddress(address + 3)) return null;
        return ReadInt32(Handle, (IntPtr)address, out int value, (IntPtr)4, out var read) && read.ToInt64() == 4 ? value : null;
    }

    /// <summary>写入一个 32 位原始值（用于 Fixnum，调用方需先 EncodeFixnum）。</summary>
    public bool WriteRawInt32(Int64 address, int raw)
    {
        if (!IsOpen || !CanWrite) return false;
        Cancellation.ThrowIfCancellationRequested();
        if (!IsValidAddress(address) || !IsValidAddress(address + 3)) return false;

        return WriteProcessMemory(Handle, (IntPtr)address, ref raw, (IntPtr)4, out var written)
               && written.ToInt64() == 4;
    }

    /// <summary>Ruby Fixnum 编码：raw = (value &lt;&lt; 1) | 1，必为奇数。</summary>
    public static int EncodeFixnum(int value)
    {
        if (value is < MinFixnum or > MaxFixnum) throw new ArgumentOutOfRangeException(nameof(value));
        return (value << 1) | 1;
    }

    public readonly record struct Region(Int64 Base, Int64 Size, uint Type, Int64 AllocationBase);

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            CloseHandle(Handle);
            Handle = IntPtr.Zero;
        }
    }

    public List<Region> EnumerateRegions(bool includeImage)
    {
        var list = new List<Region>();
        if (!IsOpen) return list;
        Cancellation.ThrowIfCancellationRequested();
        Int64 addr = 0;
        int mbiSize = Marshal.SizeOf<Mbi>();

        while (VirtualQueryEx(Handle, (IntPtr)addr, out var mbi, (IntPtr)mbiSize) != 0)
        {
            Cancellation.ThrowIfCancellationRequested();
            Int64 size = mbi.RegionSize.ToInt64();
            if (mbi.State == MemCommit && (mbi.Protect & 0x100) == 0)
            {
                uint prot = mbi.Protect & 0xFF;
                bool readable = prot is 0x02 or 0x04 or 0x08 or 0x20 or 0x40 or 0x80;
                bool wantedType = mbi.Type == MemPrivate || (includeImage && mbi.Type == MemImage);
                if (readable && wantedType && size > 0 && size <= 256L * 1024 * 1024)
                    list.Add(new Region(mbi.BaseAddress.ToInt64(), size, mbi.Type, mbi.AllocationBase.ToInt64()));
            }

            Int64 next = mbi.BaseAddress.ToInt64() + size;
            if (next <= addr || next > 0x7FFFFFFF) break;
            addr = next;
        }
        return list;
    }
}
