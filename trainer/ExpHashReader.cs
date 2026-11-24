using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace BlackSoulsTrainer;

/// <summary>
/// 从游戏内存读取角色的经验值 —— 不依赖 UI 是否打开。
///
/// ================== 实测结构 ==================
/// Game_Actor 的 @exp 是 Ruby Hash { class_id => exp }。
/// 单键 Hash 的内存布局（st_table_entry，20 字节）：
///
///   0x0DBCA5B8  C5 52 9E 92      对象 hash（高熵随机）
///   0x0DBCA5BC  00 A4 01 88      klass = 0x8801A400
///   0x0DBCA5C0  67 1D D2 60      Hash 随机种子 ← 每次启动都不同！
///   0x0DBCA5C4  03 00 00 00      key    = Fixnum(1)     职业 ID
///   0x0DBCA5C8  D7 12 00 00      record = Fixnum(2411)   经验值
///
/// ================== 为什么不能用固定标记 ==================
/// 曾以为 klass 后跟的是固定常量 0x4EAC492B——实测证伪：
/// 另一次启动时该位置是 0x60D21D67，是**随机种子**，每次运行都变。
///
/// 因此判据必须靠结构本身：
///   · klass 在 0x80xxxxxx~0x8Fxxxxxx 区间
///   · key  是 1..99 的 Fixnum（职业 ID）
///   · record 是 0..99999999 的 Fixnum（经验值）
///   · 后续 4 字节为 0 或合法堆指针
/// ================== 如何从多个候选中选出当前角色 ==================
/// 实测内存中有多个同 class 的 Hash（其他角色、历史残留、模板），
/// 用存档的 @exp 作参照：游戏运行中经验只增不减，
/// 故取「>= 存档经验」中最小的一条，即最接近当前进度的那条。
/// </summary>
public sealed class ExpHashReader
{
    private readonly IGameMemory _mem;

    public readonly record struct ExpEntry(long Addr, int ClassId, int Exp);

    public ExpHashReader(IGameMemory mem) => _mem = mem;

    /// <summary>扫描所有形如经验 Hash 条目的结构。</summary>
    private List<ExpEntry> ScanCore()
    {
        var list = new List<ExpEntry>();

        foreach (var r in _mem.EnumerateRegions(includeImage: false))
        {
            if (r.Type != 0x20000 || r.Size <= 0 || r.Size > 256L * 1024 * 1024) continue;

            long off = 0;
            while (off < r.Size)
            {
                int slice = (int)Math.Min(8 * 1024 * 1024, r.Size - off);
                int length = (int)Math.Min(slice + 20L, r.Size - off);
                if (!_mem.TryRead(r.Base + off, length, out var buf)) { off += slice; continue; }

                // 条目 20 字节：[hash][klass][seed][key][record]
                // 完整的 st_table_entry 后面还有 next 指针，这里校验它
                for (int i = 0; i < slice && i <= buf.Length - 24; i += 4)
                {
                    uint klass = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i + 4));
                    if (klass < 0x8000_0000 || klass > 0x8FFF_FFFF) continue;

                    uint hash = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i));
                    if (hash < 0x0100_0000) continue;
                    if (hash < 0x2000_0000 && (hash & 3) == 0) continue;   // 排除堆指针

                    int kRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 12));
                    int vRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 16));
                    if ((kRaw & 1) != 1 || (vRaw & 1) != 1) continue;

                    int classId = kRaw >> 1;
                    int exp = vRaw >> 1;
                    if (classId is < 1 or > 99) continue;
                    if (exp is < 0 or > 9_999_999) continue;

                    // 结构校验：record 之后的 next 必须是 0 或合法堆指针
                    uint next = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i + 20));
                    if (next != 0 && (next < 0x0100_0000 || next >= 0x2000_0000 || (next & 3) != 0))
                        continue;

                    long addr = r.Base + off + i;
                    list.Add(new ExpEntry(addr, classId, exp));
                }
                off += slice;
            }
        }
        return list;
    }

    /// <summary>扫描所有经验 Hash 条目。</summary>
    public List<ExpEntry> Scan() => ScanCore();

    /// <summary>
    /// 读取指定职业的当前经验。
    ///
    /// ================== 为什么用"最接近存档值" ==================
    /// 实测 class=1 有 51 个候选值：
    ///   0, 1, 1, 2, 3, 27, 27, 38×4, 39, 40×5, 42...206, 2411, 9620, 360000×2
    ///
    /// 其中 2411 是玩家真实值，其余是：
    ///   · 0~206   其他低级角色 / 模板
    ///   · 9620    其他角色
    ///   · 360000  上限值 / 测试数据
    ///
    /// 存档 exp=2411，游戏运行中经验只增不减，
    /// 所以真实值 = 最接近且不小于存档值的那个。
    /// 用"差值最小"而非"取最大"能避开 9620 这类异常大值。
    /// </summary>
    /// <param name="classId">职业 ID</param>
    /// <param name="saveExp">存档中的经验值（参照基准）</param>
    public int? Read(int classId, int saveExp)
    {
        var hits = Scan().Where(e => e.ClassId == classId).ToList();
        if (hits.Count == 0) return null;

        // 取与存档值差值最小的（运行中只增不减，故优先 >= 存档值的）
        var above = hits.Where(e => e.Exp >= saveExp).ToList();
        if (above.Count > 0)
            return above.OrderBy(e => e.Exp - saveExp).First().Exp;

        // 都小于存档值时（存档后未获经验），取最接近的
        return hits.OrderBy(e => Math.Abs(e.Exp - saveExp)).First().Exp;
    }
}
