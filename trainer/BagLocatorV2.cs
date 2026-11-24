using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace BlackSoulsTrainer;

/// <summary>
/// 背包定位器 v2 —— 基于存档权威数据反查内存地址。
///
/// ================== 为什么旧方案失败 ==================
/// 旧方案按"2KB 分簇 + 内部引用闭环"找背包，只能找到 11 项。
/// 实测证明真实背包条目**散落在 0x0DC00000 ~ 0x0DC80000 约 512KB 范围内**，
/// 不是紧密聚簇：
///   ID 3  @0x0DC41000    ID 4  @0x0DC5818C   (相距 0x1718C)
///   ID 47 @0x0DC410E0    ID 18 @0x0DC23940   (相距 0x1D7A0)
///
/// 且写入验证：ID 4 @0x0DC5818C 写入 55，游戏内立即生效。
///
/// ================== 新方案 ==================
/// 1. 从存档读取权威物品清单（ID → 数量）
/// 2. 在内存中搜索所有 (Fixnum ID, Fixnum 数量) 精确匹配
/// 3. 对每个 ID 选取地址最靠近主聚集区的那一处
/// 4. 若存档不可用，退回"内部引用闭环"启发式
///
/// ================== 条目结构（32 字节）==================
///   +0x00  hash      高熵随机值
///   +0x04  Fixnum    物品 ID
///   +0x08  Fixnum    数量      ← 改这里
///   +0x0C  指针      next
///   +0x10  指针
///   +0x18  0x61xxxxxx  连续分配的对象头
///   +0x1C  0x8002xx00  klass
/// </summary>
public sealed class BagLocatorV2
{
    private readonly IGameMemory _mem;

    public readonly record struct Entry(long IdAddr, long EntryBase, int ItemId, int Qty)
    {
        /// <summary>数量字段地址 = 条目基址 + 0x08</summary>
        public long QtyAddr => EntryBase + 0x08;
        public long Addr => QtyAddr;
    }

    public BagLocatorV2(IGameMemory mem) => _mem = mem;

    /// <summary>背包主聚集区（实测 14 项中 11 项在此附近）</summary>
    private const long MainZoneLo = 0x0DC0_0000;
    private const long MainZoneHi = 0x0DC8_0000;

    /// <summary>
    /// 用存档的权威物品清单定位背包。
    /// </summary>
    /// <param name="saveItems">存档中的 (ID, 数量) 列表</param>
    public List<Entry> FindBySave(IReadOnlyList<(int Id, int Qty)> saveItems)
    {
        if (saveItems.Count == 0) return FindByClosure();

        return FindBySaves(new[] { saveItems })[0];
    }

    /// <summary>Match all saves with one memory pass.</summary>
    public List<List<Entry>> FindBySaves(IReadOnlyList<IReadOnlyList<(int Id, int Qty)>> saves)
    {
        var wanted = saves.SelectMany(items => items).ToHashSet();
        var picks = new Dictionary<(int Id, int Qty), Entry>();
        if (wanted.Count == 0) return saves.Select(_ => new List<Entry>()).ToList();
        foreach (var region in _mem.EnumerateRegions(false))
        {
            for (long offset = 0; offset < region.Size;)
            {
                int slice = (int)Math.Min(8 * 1024 * 1024, region.Size - offset);
                int length = (int)Math.Min(slice + 16L, region.Size - offset);
                if (_mem.TryRead(region.Base + offset, length, out var buffer))
                {
                    for (int i = 0; i < slice && i <= buffer.Length - 20; i += 4)
                    {
                        int idRaw = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(i + 4));
                        int qtyRaw = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(i + 8));
                        if ((idRaw & 1) == 0 || (qtyRaw & 1) == 0) continue;
                        var key = (Id: idRaw >> 1, Qty: qtyRaw >> 1);
                        if (!wanted.Contains(key) || !StructValid(buffer, i)) continue;
                        long address = region.Base + offset + i;
                        var entry = new Entry(address + 4, address, key.Id, key.Qty);
                        if (!picks.TryGetValue(key, out var previous) || Prefer(entry, previous))
                            picks[key] = entry;
                    }
                }
                offset += slice;
            }
        }
        return saves.Select(items => items.Distinct().Where(picks.ContainsKey)
            .Select(key => picks[key]).OrderBy(entry => entry.ItemId).ToList()).ToList();
    }

    private static bool Prefer(Entry candidate, Entry previous)
    {
        bool inZone = candidate.IdAddr >= MainZoneLo && candidate.IdAddr < MainZoneHi;
        bool wasInZone = previous.IdAddr >= MainZoneLo && previous.IdAddr < MainZoneHi;
        return inZone != wasInZone ? inZone :
            Math.Abs(candidate.IdAddr - MainZoneLo) < Math.Abs(previous.IdAddr - MainZoneLo);
    }

    /// <summary>
    /// 校验从 <paramref name="hashOff"/> 起始的 32 字节是否为真实背包条目。
    ///
    /// ================== 实测结构 ==================
    ///   0x0F42A5EC  88072600   klass（0x88xxxxxx 形式）
    ///   0x0F42A5F0  691C48C1   hash   高熵随机值（**奇偶都有可能**）
    ///   0x0F42A5F4  [3]        ID     Fixnum
    ///   0x0F42A5F8  [56]       数量   Fixnum
    ///   0x0F42A5FC  00000000   next
    ///   0x0F42A600  0F42A7B0   ptr
    ///
    /// 反例（必须排除的副本）：
    ///   hash = 0x00000001 / 0x00000004 / 0x0572842C / 0x0EAEA5F0 等
    ///   小整数或堆指针 —— 这些是 Ruby 内部表结构，写入游戏不认。
    /// </summary>
    private static bool StructValid(ReadOnlySpan<byte> buf, int hashOff)
    {
        if (hashOff < 0 || hashOff + 20 > buf.Length) return false;

        uint hash = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(hashOff));

        // hash 必须是高熵值：排除小整数
        if (hash < 0x0100_0000) return false;

        // 排除"看起来像堆指针"的值（落在合法堆区间且 4 字节对齐）
        // 真实 hash 是随机的，恰好落在这个区间且对齐的概率很低，
        // 但 Ruby 内部结构里的指针会大量命中，必须排除。
        if (hash >= 0x0100_0000 && hash < 0x2000_0000 && (hash & 3) == 0) return false;

        return true;
    }


    /// <summary>
    /// 兜底：用"内部引用闭环"启发式（无存档时）。
    /// 实测只能找到 11 项，但不需要外部数据。
    /// </summary>
    public List<Entry> FindByClosure()
    {
        var all = ScanAll();

        List<Entry>? best = null;
        int bestIr = 0;

        foreach (var g in all.GroupBy(e => e.EntryBase & ~0x7FFL))
        {
            var items = g.ToList();
            var bases = items.Select(e => e.EntryBase).ToHashSet();
            int ir = 0;
            foreach (var e in items)
            {
                foreach (int off in new[] { 0x0C, 0x10 })
                {
                    if (_mem.ReadRawInt32(e.EntryBase + off) is int p && p != 0 && bases.Contains(p)) ir++;
                }
            }
            if (ir > bestIr) { bestIr = ir; best = items; }
        }

        return best ?? new List<Entry>();
    }

    /// <summary>扫描全内存所有符合条目特征的位置。</summary>
    public List<Entry> ScanAll()
    {
        var list = new List<Entry>();

        foreach (var r in _mem.EnumerateRegions(includeImage: false))
        {
            if (r.Type != 0x20000 || r.Size <= 0 || r.Size > 256L * 1024 * 1024) continue;

            long off = 0;
            while (off < r.Size)
            {
                int slice = (int)Math.Min(8 * 1024 * 1024, r.Size - off);
                int readLength = (int)Math.Min(slice + 16L, r.Size - off);
                if (!_mem.TryRead(r.Base + off, readLength, out var buf)) { off += slice; continue; }

                for (int hashOffset = 0; hashOffset < slice && hashOffset <= buf.Length - 20; hashOffset += 4)
                {
                    if (!StructValid(buf, hashOffset)) continue;
                    int i = hashOffset + 4;

                    int idRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i));
                    if ((idRaw & 1) != 1 || idRaw <= 0) continue;

                    int qtyRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 4));
                    if ((qtyRaw & 1) != 1 || qtyRaw < 0) continue;

                    int id = idRaw >> 1, qty = qtyRaw >> 1;
                    if (id is < 1 or > 2000 || qty is < 0 or > 9999) continue;

                    long baseAddr = r.Base + off + i - 0x04;
                    list.Add(new Entry(r.Base + off + i, baseAddr, id, qty));
                }
                off += slice;
            }
        }
        return list;
    }

    public bool WriteQty(Entry e, int qty)
    {
        if (qty is < 0 or > 9999 || e.ItemId is < 1 or > 2000) return false;
        if (e.IdAddr != e.EntryBase + 4 || !_mem.TryRead(e.EntryBase, 20, out var buffer)) return false;
        if (!StructValid(buffer, 0)) return false;
        if (BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(4)) != GameMemory.EncodeFixnum(e.ItemId)) return false;
        int current = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(8));
        if ((current & 1) == 0 || (current >> 1) is < 0 or > 9999) return false;
        return _mem.WriteRawInt32(e.QtyAddr, GameMemory.EncodeFixnum(qty));
    }

}
