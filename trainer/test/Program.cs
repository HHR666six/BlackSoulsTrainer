using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using BlackSoulsTrainer;

internal static class Program
{
    private static int _passed;
    private const int Chunk = 8 * 1024 * 1024;
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [STAThread]
    private static int Main()
    {
        Control.CheckForIllegalCrossThreadCalls = true;
        try
        {
            Run("Initial game title excludes the sequel", () =>
            {
                var directory = Directory.CreateTempSubdirectory("trainer-title-");
                var ini = Path.Combine(directory.FullName, "Game.ini");
                try
                {
                    File.WriteAllText(ini, "[Game]\nTitle=BLACK SOULS II\n");
                    Check(!GameMemory.IsFirstGame(directory.FullName), "The initial trainer accepted the sequel");
                    File.WriteAllText(ini, "[Game]\nTitle = BLACK SOULS\n");
                    Check(GameMemory.IsFirstGame(directory.FullName), "The initial trainer rejected its own target");
                }
                finally
                {
                    File.Delete(ini);
                    directory.Delete();
                }
            });
            Run("Multi-save scan, boundary overlap and odd hash", () =>
            {
                var memory = new FakeMemory(Chunk + 128);
                memory.Bag(Chunk - 8, 3, 34);
                memory.Bag(64, 4, 2);
                var saves = Enumerable.Range(0, 24).Select(_ => (IReadOnlyList<(int Id, int Qty)>)
                    new[] { (3, 34), (4, 2) }).ToList();
                var bag = new BagLocatorV2(memory);
                var entries = bag.FindBySaves(saves);
                Check(entries.All(list => list.Count == 2), "Missing cross-block bag entry");
                Check(memory.Enumerations == 1 && memory.Reads == 2, "Scanned more than once");
                var all = bag.ScanAll();
                Check(all.Count(e => e.ItemId == 3) == 1, "Boundary duplicate or missing entry");
            });
            Run("Unstructured matching integers are not writable entries", () =>
            {
                var memory = new FakeMemory(64);
                memory.Fix(4, 3); memory.Fix(8, 34);
                Check(new BagLocatorV2(memory).FindBySave(new[] { (3, 34) }).Count == 0, "False positive");
            });
            Run("Bag writes validate identity and quantity range", () =>
            {
                var memory = new FakeMemory(64);
                memory.Bag(0, 3, 34);
                var bag = new BagLocatorV2(memory);
                var entry = bag.FindBySave(new[] { (3, 34) }).Single();
                Check(bag.WriteQty(entry, 99), "Valid write rejected");
                Check(memory.ReadRawInt32(entry.QtyAddr) == GameMemory.EncodeFixnum(99), "Wrong quantity");
                Check(!bag.WriteQty(entry, -1) && !bag.WriteQty(entry, 10000), "Range accepted");
                memory.Fix(4, 4);
                Check(!bag.WriteQty(entry, 66) && memory.Writes == 1, "Stale address written");
            });
            Run("Party search rejects truncated tail without throwing", () =>
            {
                var memory = new FakeMemory(16);
                memory.Fix(0, 100); memory.Fix(4, 2); memory.Fix(12, 2);
                Check(new PartyLocator(memory).Find(100, 2) is null, "Truncated party accepted");
            });
            Run("Zero souls and party spanning a chunk boundary", () =>
            {
                var memory = new FakeMemory(Chunk + 64);
                int offset = Chunk - 8;
                memory.Party(offset, 0);
                var locator = new PartyLocator(memory);
                var party = locator.Find(0, 5, 2);
                Check(party.HasValue && party.Value.GoldAddr == FakeMemory.Base + offset, "Zero soul party missed");
                Check(locator.WriteGold(party!.Value, 100), "Zero soul write failed");
                memory.Put(offset + 12, 0);
                Check(locator.ReadGold(party.Value) is null && !locator.WriteGold(party.Value, 200), "Stale party written");
            });
            Run("Auto locator does not return an address-zero candidate", () =>
            {
                var memory = new FakeMemory(256);
                memory.Actor(0, 100, 0, 8);
                var locator = new AutoLocator(memory);
                Check(locator.LocateHeuristic() is null, "Default struct returned as a match");
                Check(locator.Locate(8, 100, 0)?.HpAddr == FakeMemory.Base + 4, "Zero MP exact lookup failed");
                Check(locator.Locate(8, 101, 0) is null, "Explicit HP silently ignored");
                Check(memory.Enumerations == 1, "Repeated actor scan");
            });
            Run("Manual HP/MP match respects explicit zero and mismatch", () =>
            {
                var memory = new FakeMemory(128);
                memory.Actor(0, 100, 0, 8);
                var locator = new AddressLocator(memory);
                Check(locator.FindCharacter(100, 0) is not null, "Zero MP failed");
                Check(locator.FindCharacter(100, 1) is null, "MP constraint ignored");
            });
            Run("UI text spanning a chunk boundary", () =>
            {
                var memory = new FakeMemory(Chunk + 64);
                int offset = Chunk - 16;
                memory.Put(offset, unchecked((int)0x691C48C1));
                memory.Fix(offset + 8, 304); memory.Fix(offset + 12, 120);
                memory.Fix(offset + 16, 100); memory.Fix(offset + 20, 20);
                memory.Fix(offset + 24, 2411); memory.Fix(offset + 28, 2);
                Check(new UiValueReader(memory).Read().ExpCur == 2411, "UI value missed");
            });
            Run("Experience record spanning a chunk boundary", () =>
            {
                var memory = new FakeMemory(Chunk + 64);
                int offset = Chunk - 12;
                memory.Put(offset, unchecked((int)0x691C48C1));
                memory.Put(offset + 4, unchecked((int)0x8801A400));
                memory.Put(offset + 8, unchecked((int)0x60D21D67));
                memory.Fix(offset + 12, 1); memory.Fix(offset + 16, 2411);
                Check(new ExpHashReader(memory).Read(1, 2400) == 2411, "Experience missed");
            });
            Run("Fixnum range and round trips", () =>
            {
                foreach (int value in new[] { -1_073_741_824, -1, 0, 1, 999_999_999, 1_073_741_823 })
                    Check(GameMemory.EncodeFixnum(value) >> 1 == value, "Round trip failed");
                Throws<ArgumentOutOfRangeException>(() => GameMemory.EncodeFixnum(int.MaxValue));
            });
            Run("Attribute targets honor buffs, game caps and Ruby integer limits", () =>
            {
                var parameter = ActorStats.CreateParameter(ActorStats.Atk, 100, 100, 90, 2, 5, 100, 1.5, 1, 0);
                Check(parameter.Value == 219, "Growth, equipment or buff calculation changed");
                Check(parameter.ClosestTo(230).Value == 230, "Reachable target not selected");
                Check(parameter.ClosestTo(int.MaxValue).Value == 9999, "Target exceeded game cap");
                Check(parameter.ClosestTo(int.MinValue).Value == 1, "Target went below game floor");
                var rounded = new ActorStats.Parameter(10, 0, 0, 2, 1, 9999);
                Check(rounded.ClosestTo(21) == (0, 20), "Tied target should keep the current bonus");
                Check(ItemTable.NameOf(19) == "罪人的灵魂" && ItemTable.NameOf(52) == "亚特兰蒂斯的招待状",
                    "The corrected built-in item names did not survive migration");
            });
            Run("Real Win32 self-process reads, writes, invalid range and cancellation", () =>
            {
                using var memory = OpenSelf();
                IntPtr allocation = VirtualAlloc((IntPtr)0x20000000, (UIntPtr)4096, 0x3000, 4);
                Check(allocation != IntPtr.Zero, "Allocation failed");
                try
                {
                    Check(memory.IsAlive, "Process incorrectly marked exited");
                    long address = allocation.ToInt64();
                    Check(memory.WriteRawInt32(address, 12345), "WriteProcessMemory failed");
                    Check(memory.ReadRawInt32(address) == 12345, "ReadProcessMemory failed");
                    Check(!memory.TryRead(address, -1, out var buffer) && buffer.Length == 0, "Negative allocation");
                    Check(!memory.TryRead(0x7ffffffe, 4, out buffer) && buffer.Length == 0, "Overflow accepted");
                    using var cancel = new CancellationTokenSource();
                    cancel.Cancel(); memory.Cancellation = cancel.Token;
                    Throws<OperationCanceledException>(() => memory.TryRead(address, 4, out _));
                    Throws<OperationCanceledException>(() => memory.EnumerateRegions(false));
                    memory.Cancellation = default;
                }
                finally { VirtualFree(allocation, UIntPtr.Zero, 0x8000); }
            });
            Run("Guard pages excluded and large private regions retained", () =>
            {
                using var memory = OpenSelf();
                IntPtr large = VirtualAlloc((IntPtr)0x20000000, (UIntPtr)(80 * 1024 * 1024), 0x3000, 4);
                IntPtr guard = VirtualAlloc((IntPtr)0x30000000, (UIntPtr)4096, 0x3000, 0x104);
                Check(large != IntPtr.Zero && guard != IntPtr.Zero, "Allocation failed");
                try
                {
                    var regions = memory.EnumerateRegions(false);
                    Check(regions.Any(r => r.Base == large.ToInt64() && r.Size >= 80L * 1024 * 1024), "Large region excluded");
                    Check(!regions.Any(r => r.Base == guard.ToInt64()), "Guard page included");
                }
                finally { VirtualFree(large, UIntPtr.Zero, 0x8000); VirtualFree(guard, UIntPtr.Zero, 0x8000); }
            });
            Run("UI remains responsive, serializes work and supports cancellation", TestUi);
            Run("Close during background operation waits for cancellation", TestClose);
            Benchmark();
            Console.WriteLine($"PASS: {_passed} regression checks");
            return 0;
        }
        catch (Exception exception) { Console.Error.WriteLine(exception); return 1; }
    }

    private static void TestUi()
    {
        RunUiTest(async form =>
        {
            using var timer = new System.Windows.Forms.Timer { Interval = 15 };
            int ticks = 0;
            timer.Tick += (_, _) => ticks++;
            timer.Start();
            bool ranSecond = false;
            var pending = StartOperation(form, () => Task.Run(async () => await Task.Delay(200)));
            await StartOperation(form, () => { ranSecond = true; return Task.CompletedTask; });
            await pending;
            Check(ticks >= 2 && !ranSecond, "UI blocked or overlapping operation allowed");
            Check(Field<Button>(form, "_btnAttach").Enabled, "Buttons not restored");
            var cancelled = StartOperation(form, async () =>
            {
                var source = Field<CancellationTokenSource>(form, "_operationCancellation");
                await Task.Delay(5000, source.Token);
            });
            Field<CancellationTokenSource>(form, "_operationCancellation").Cancel();
            await cancelled;
            Check(Field<Label>(form, "_lblStatus").Text.Contains("取消"), "Cancellation not reported");
            Check(!Field<bool>(form, "_busy"), "Busy state stuck");
            Field<CheckBox>(form, "_chkLockHp").Checked = true;
            typeof(MainForm).GetMethod("ResetLocatedState", Private)!.Invoke(form, null);
            Check(!Field<CheckBox>(form, "_chkLockHp").Checked, "Lock survived reset");
        });
    }

    private static void TestClose()
    {
        bool closed = false;
        RunUiTest(async form =>
        {
            var pending = StartOperation(form, async () =>
            {
                var source = Field<CancellationTokenSource>(form, "_operationCancellation");
                await Task.Delay(5000, source.Token);
            });
            form.FormClosed += (_, _) => closed = true;
            form.Close();
            await pending;
        });
        Check(closed, "Pending operation prevented closing");
    }

    private static void RunUiTest(Func<MainForm, Task> test)
    {
        using var form = new MainForm { ShowInTaskbar = false, Opacity = 0 };
        Exception? failure = null;
        bool completed = false;
        form.Shown += async (_, _) =>
        {
            try { await test(form); completed = true; }
            catch (Exception exception) { failure = exception; }
            finally { if (!form.IsDisposed) form.Close(); }
        };
        Application.Run(form);
        if (failure is not null) throw failure;
        // Closing a pending operation may end the loop before its caller continuation.
        Check(completed || form.IsDisposed, "UI test did not complete");
    }

    private static void Benchmark()
    {
        var memory = new FakeMemory(2 * 1024 * 1024);
        memory.Bag(128, 3, 34);
        var saves = Enumerable.Range(0, 24).Select(_ => (IReadOnlyList<(int Id, int Qty)>)new[] { (3, 34) }).ToList();
        var bag = new BagLocatorV2(memory);
        bag.FindBySaves(saves);
        memory.Enumerations = memory.Reads = 0;
        var watch = Stopwatch.StartNew();
        foreach (var save in saves) bag.FindBySave(save);
        watch.Stop();
        long repeatedMs = watch.ElapsedMilliseconds;
        int repeatedPasses = memory.Enumerations;
        memory.Enumerations = memory.Reads = 0;
        watch.Restart();
        bag.FindBySaves(saves);
        watch.Stop();
        Console.WriteLine($"Synthetic benchmark (24 saves, 2 MiB): repeated={repeatedPasses} passes/{repeatedMs} ms; batched={memory.Enumerations} pass/{watch.ElapsedMilliseconds} ms");
    }

    private static Task StartOperation(MainForm form, Func<Task> operation) =>
        (Task)typeof(MainForm).GetMethod("RunOperationAsync", Private)!.Invoke(form, new object[] { operation, false })!;
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, Private)!.GetValue(instance)!;
    private static void Pump(Task task)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted && watch.ElapsedMilliseconds < 10000) { Application.DoEvents(); Thread.Sleep(1); }
        Check(task.IsCompleted, "UI task timeout");
        task.GetAwaiter().GetResult();
    }
    private static GameMemory OpenSelf()
    {
        IntPtr handle = OpenProcess(0x438, false, Environment.ProcessId);
        Check(handle != IntPtr.Zero, "OpenProcess failed");
        return (GameMemory)Activator.CreateInstance(typeof(GameMemory), Private, null, new object[] { handle }, null)!;
    }
    private static void Run(string name, Action action) { action(); _passed++; Console.WriteLine("PASS " + name); }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protection);
    [DllImport("kernel32.dll")] private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);
}

internal sealed class FakeMemory : IGameMemory
{
    internal const long Base = 0x0DC00000;
    private readonly byte[] _data;
    internal int Enumerations, Reads, Writes;
    internal FakeMemory(int length) => _data = new byte[length];
    internal void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(_data.AsSpan(offset), value);
    internal void Fix(int offset, int value) => Put(offset, GameMemory.EncodeFixnum(value));
    internal void Bag(int offset, int id, int qty)
    {
        Put(offset, unchecked((int)0x691C48C1)); Fix(offset + 4, id); Fix(offset + 8, qty);
    }
    internal void Party(int offset, int gold)
    {
        Fix(offset, gold); Fix(offset + 4, 5); Put(offset + 8, 0x0dc01000); Fix(offset + 12, 2); Fix(offset + 16, 2);
    }
    internal void Actor(int offset, int hp, int mp, int level)
    {
        Fix(offset, mp); Fix(offset + 4, hp); Put(offset + 8, 0); Put(offset + 12, 0x0dc01000); Fix(offset + 4 + 0x70, level);
    }
    public bool TryRead(long address, int length, out byte[] buffer)
    {
        Reads++; buffer = Array.Empty<byte>();
        long offset = address - Base;
        if (offset < 0 || length < 0 || offset + length > _data.Length) return false;
        buffer = _data.AsSpan((int)offset, length).ToArray(); return true;
    }
    public int? ReadRawInt32(long address) => TryRead(address, 4, out var data) ? BitConverter.ToInt32(data) : null;
    public bool WriteRawInt32(long address, int raw)
    {
        if (address < Base || address + 4 > Base + _data.Length) return false;
        Writes++; Put((int)(address - Base), raw); return true;
    }
    public List<GameMemory.Region> EnumerateRegions(bool includeImage)
    {
        Enumerations++; return new() { new GameMemory.Region(Base, _data.Length, 0x20000, Base) };
    }
}
