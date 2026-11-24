using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace BlackSoulsTrainer;

/// <summary>
/// 自动定位玩家角色 —— 不依赖用户输入当前 HP。
///
/// ================== 实测 Game_Actor 布局 ==================
/// 从 HP 地址起算：
///
///   +0x00  [当前HP]   Fixnum
///   +0x04  0
///   +0x08  堆指针（属性数组）
///   ...
///   +0x70  [等级]     Fixnum   ← 实测 0x0D78C7E0 + 0x70 = 8 (Lv8)
///
/// 实测样本：
///   0x0D78C7DC  [1033]  MP
///   0x0D78C7E0  [2636]  HP
///   0x0D78C850  [8]     等级（= HP + 0x70）
///
/// 注意：职业字段的偏移不稳定（实测在 GC 搬移后会变），
/// 因此只把「等级」作为主判据。
///
/// ================== 自动定位算法 ==================
/// 1. 扫描全场 [MP][HP][0][合法堆指针] 结构
/// 2. 校验 +0x70 是 1..99 的等级值（Fixnum）
/// 3. 与存档等级比对；命中多个时取 HP 最大的（玩家血量通常最高）
/// 4. 若等级也不吻合，退回「等级最高且 MP>0」的启发式
/// </summary>
public sealed class AutoLocator
{
    private readonly IGameMemory _mem;

    /// <summary>等级字段相对 HP 的偏移（实测 +0x70）。</summary>
    private List<Candidate>? _candidates;
    public void Refresh() => _candidates = null;

    private const int LevelOffset = 0x70;

    public AutoLocator(IGameMemory mem) => _mem = mem;

    public readonly record struct Candidate(
        long HpAddr, long MpAddr, int Hp, int Mp, int Level);

    /// <summary>扫描所有带等级字段的角色对象。</summary>
    private List<Candidate> ScanCandidates()
    {
        if (_candidates is not null) return _candidates;
        var result = new List<Candidate>();
        var seen = new HashSet<long>();

        foreach (var r in _mem.EnumerateRegions(includeImage: false))
        {
            if (r.Type != 0x20000 || r.Size <= 0 || r.Size > 256L * 1024 * 1024) continue;

            long off = 0;
            while (off < r.Size)
            {
                int slice = (int)Math.Min(8 * 1024 * 1024, r.Size - off);
                int readLen = (int)Math.Min(slice + 0x90, r.Size - off);
                if (!_mem.TryRead(r.Base + off, readLen, out var buf)) { off += slice; continue; }

                for (int i = 0; i <= buf.Length - 0x80; i += 4)
                {
                    // [MP][HP][0][ptr]
                    int mpRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i));
                    int hpRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 4));
                    int pad = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 8));
                    uint ptr = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i + 12));

                    if ((mpRaw & 1) != 1 || (hpRaw & 1) != 1) continue;
                    if (pad != 0) continue;
                    if (ptr < 0x0300_0000 || ptr >= 0x2000_0000 || (ptr & 3) != 0) continue;

                    int mp = mpRaw >> 1, hp = hpRaw >> 1;
                    if (mp is < 0 or > 999_999) continue;
                    if (hp is < 1 or > 9_999_999) continue;

                    // HP + 0x70 = 等级
                    int lvRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 4 + LevelOffset));
                    if ((lvRaw & 1) != 1) continue;
                    int level = lvRaw >> 1;
                    if (level is < 1 or > 99) continue;

                    long hpAddr = r.Base + off + i + 4;
                    if (!seen.Add(hpAddr)) continue;
                    result.Add(new Candidate(hpAddr, r.Base + off + i, hp, mp, level));
                }
                off += slice;
            }
        }
        return _candidates = result;
    }

    /// <summary>
    /// 用存档等级匹配玩家角色。
    ///
    /// ================== 候选干扰与过滤 ==================
    /// 实测内存中有 185 个带等级字段的结构，包含：
    ///   · 玩家当前角色（真实）        HP=774   MP=122   Lv=8
    ///   · 历史残留 / 其他角色数据      HP=589850 MP=9
    ///   · 数组占位（HP==MP）           HP=15152 MP=15152
    ///   · 怪物模板（MP=0 或 HP 过小）  HP=2     MP=1
    ///
    /// 单靠等级会误命中。实测过滤后 Lv8 只剩 1 个合理候选。
    ///
    /// 过滤条件：
    ///   · HP 在 100~50000（真实角色血量范围）
    ///   · MP 在 1~10000
    ///   · MP &lt; HP（魔法值不会超过生命值）
    /// 多个候选时取 HP 最大的（玩家通常血量最高）。
    /// </summary>
    public Candidate? Locate(int saveLevel, int? knownHp = null, int? knownMp = null)
    {
        var cands = ScanCandidates();
        if (cands.Count == 0) return null;

        // 1) 有 UI 精确值时直接匹配（最可靠）
        if (knownHp is int kh && kh > 0)
        {
            var exact = cands.FirstOrDefault(c => c.Hp == kh
                                                  && (knownMp is not int km || c.Mp == km));
            if (exact.HpAddr != 0) return exact;
            return null;
        }

        // 2) 等级 + 数值合理性
        var filtered = cands.Where(c => c.Level == saveLevel
                                        && c.Hp is >= 100 and <= 50_000
                                        && c.Mp is >= 1 and <= 10_000
                                        && c.Mp < c.Hp)
                            .OrderByDescending(c => c.Hp)
                            .ToList();
        if (filtered.Count > 0) return filtered[0];

        // 3) 放宽：只要等级吻合且 MP>0
        var byLevel = cands.Where(c => c.Level == saveLevel && c.Mp > 0)
                           .OrderByDescending(c => c.Hp).ToList();
        return byLevel.Count > 0 ? byLevel[0] : null;
    }

    /// <summary>
    /// 无 UI 时推断当前加载的是哪个存档：
    /// 对每个存档的等级做定位，谁能找到合理角色就是当前存档。
    /// </summary>
    public (int Level, Candidate Hit)? IdentifyActiveSave(IEnumerable<int> candidateLevels)
    {
        foreach (int lv in candidateLevels)
        {
            var hit = Locate(lv);
            if (hit is { } h) return (lv, h);
        }
        return null;
    }

    /// <summary>
    /// 无存档信息时：取等级最高、MP>0 且 MP≠HP 的候选。
    /// </summary>
    public Candidate? LocateHeuristic()
    {
        var cands = ScanCandidates();
        if (cands.Count == 0) return null;
        return cands.Where(c => c.Mp > 0 && c.Mp != c.Hp && c.Mp % 65536 != 0)
                    .OrderByDescending(c => c.Level)
                    .ThenByDescending(c => c.Hp)
                    .Select(c => (Candidate?)c).FirstOrDefault();
    }
}
