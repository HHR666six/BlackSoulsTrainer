using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace BlackSoulsTrainer;

/// <summary>
/// Game_Party 对象定位器 —— 精确定位金钱（灵魂）地址。
///
/// ================== 实测确认的结构 ==================
/// 在 0x0DBA4F80 处找到 Game_Party 对象：
///
///   0x0DBA4F80  [0]                填充
///   0x0DBA4F84  [Fixnum @gold]     金钱/灵魂   ← 改这里
///   0x0DBA4F88  [Fixnum @steps]    步数
///   0x0DBA4F8C  [堆指针]
///   0x0DBA4F90  [Fixnum @menu_actor_id]
///   0x0DBA4F94  [Fixnum @target_actor_id]
///
/// 实测数据：@gold=99419, @steps=2030, @menu_actor_id=2 —— 三者与存档完全吻合。
///
/// ================== 为什么这是真地址 ==================
/// 按值 99419 全内存搜索只得到 4 处命中：
///   0x0D917D00 / 0x0DA2138C / 0x0DB99D88 —— 写入后游戏无反应（副本）
///   0x0DBA4F84                            —— 写入后游戏立即变化（真身）
///
/// 因此判据是**三元组结构**，而不是单纯的值匹配：
///   [gold][steps][ptr][menu_actor][target_actor] 连续排列
/// </summary>
public sealed class PartyLocator
{
    private readonly IGameMemory _mem;

    public readonly record struct Party(long GoldAddr, int Gold, int Steps, int MenuActorId, int TargetActorId)
    {
    }

    public PartyLocator(IGameMemory mem) => _mem = mem;

    /// <summary>
    /// 用存档的 @gold 与 @steps 双值定位 Game_Party。
    /// 两个值同时匹配时结果唯一。
    /// </summary>
    public Party? Find(int saveGold, int saveSteps, int? saveMenuActor = null)
    {
        if (saveGold < 0) return null;

        int goldRaw = GameMemory.EncodeFixnum(saveGold);
        var candidates = new List<Party>();

        foreach (var r in _mem.EnumerateRegions(includeImage: false))
        {
            if (r.Type != 0x20000 || r.Size <= 0 || r.Size > 256L * 1024 * 1024) continue;

            long off = 0;
            while (off < r.Size)
            {
                int slice = (int)Math.Min(8 * 1024 * 1024, r.Size - off);
                int length = (int)Math.Min(slice + 16L, r.Size - off);
                if (!_mem.TryRead(r.Base + off, length, out var buf)) { off += slice; continue; }

                for (int i = 0; i <= buf.Length - 20; i += 4)
                {
                    if (BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i)) != goldRaw) continue;

                    int stepsRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 4));
                    if ((stepsRaw & 1) != 1) continue;
                    int steps = stepsRaw >> 1;
                    if (steps < 0) continue;

                    // 步数为 0 时不作为判据（信息量不足）
                    if (saveSteps > 0 && steps != saveSteps) continue;

                    long goldAddr = r.Base + off + i;

                    // 后两个字段应为 menu_actor_id / target_actor_id
                    int menuRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x0C));
                    int targRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x10));

                    int menu = (menuRaw & 1) == 1 ? menuRaw >> 1 : -1;
                    int targ = (targRaw & 1) == 1 ? targRaw >> 1 : -1;

                    if (menu is < 1 or > 10 || targ is < 0 or > 10) continue;

                    // 有存档的 menu_actor_id 时进一步校验
                    if (saveMenuActor is { } sma && menu != sma) continue;

                    candidates.Add(new Party(goldAddr, saveGold, steps, menu, targ));
                }
                off += slice;
            }
        }

        if (candidates.Count == 0) return null;

        // 多个候选时取 menu_actor_id 合理的那个
        return candidates
            .OrderBy(c => c.MenuActorId is >= 1 and <= 10 ? 0 : 1)
            .ThenBy(c => Math.Abs(c.GoldAddr - 0x0DBA4F84L))
            .First();
    }


    /// <summary>
    /// 只按 @gold 定位 Game_Party（不求步数匹配）。
    /// 用于"反查当前加载的是哪个存档"：先拿到内存里的真实步数，
    /// 再与各存档的 @steps 比对。
    /// </summary>
    public Party? FindByGoldOnly(int gold)
    {
        if (gold <= 0) return null;

        int goldRaw = GameMemory.EncodeFixnum(gold);
        var candidates = new List<Party>();

        foreach (var r in _mem.EnumerateRegions(includeImage: false))
        {
            if (r.Type != 0x20000 || r.Size <= 0 || r.Size > 256L * 1024 * 1024) continue;

            long off = 0;
            while (off < r.Size)
            {
                int slice = (int)Math.Min(8 * 1024 * 1024, r.Size - off);
                int length = (int)Math.Min(slice + 16L, r.Size - off);
                if (!_mem.TryRead(r.Base + off, length, out var buf)) { off += slice; continue; }

                for (int i = 0; i <= buf.Length - 20; i += 4)
                {
                    if (BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i)) != goldRaw) continue;

                    // 紧跟的步数必须是合法 Fixnum
                    int stepsRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 4));
                    if ((stepsRaw & 1) != 1) continue;
                    int steps = stepsRaw >> 1;
                    if (steps < 0) continue;

                    // 再后面应是 menu_actor_id / target_actor_id
                    int menuRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x0C));
                    int targRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x10));
                    int menu = (menuRaw & 1) == 1 ? menuRaw >> 1 : -1;
                    int targ = (targRaw & 1) == 1 ? targRaw >> 1 : -1;

                    // 角色 ID 必须在合理范围（1..10），排除噪声
                    if (menu is < 1 or > 10 || targ is < 0 or > 10) continue;

                    candidates.Add(new Party(r.Base + off + i, gold, steps, menu, targ));
                }
                off += slice;
            }
        }

        if (candidates.Count == 0) return null;
        return candidates.OrderBy(c => Math.Abs(c.GoldAddr - 0x0DBA4F84L)).First();
    }

    /// <summary>写入金钱。</summary>
    public bool WriteGold(Party p, int value)
    {
        if (value is < 0 or > 999_999_999 || ReadGold(p) is null) return false;
        return _mem.WriteRawInt32(p.GoldAddr, GameMemory.EncodeFixnum(value));
    }

    public int? ReadGold(Party p)
    {
        if (!_mem.TryRead(p.GoldAddr, 20, out var buffer)) return null;
        int raw = BinaryPrimitives.ReadInt32LittleEndian(buffer);
        int steps = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(4));
        int menu = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(12));
        int target = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(16));
        if ((raw & 1) == 0 || (steps & 1) == 0 || (steps >> 1) < 0) return null;
        if ((menu & 1) == 0 || (menu >> 1) is < 1 or > 10) return null;
        if ((target & 1) == 0 || (target >> 1) is < 0 or > 10) return null;
        int value = raw >> 1;
        return value is >= 0 and <= 999_999_999 ? value : null;
    }
}
