using System.Buffers.Binary;

namespace BlackSoulsTrainer;

/// <summary>
/// 角色 HP/MP 地址定位。
///
/// ================== 实测结构 ==================
/// 内存中 [MP][HP][0][堆指针] 四字段连续排列：
///
///   0x0D7C321C  [Fixnum MP]      ← MP
///   0x0D7C3220  [Fixnum HP]      ← HP（紧邻 MP 之后）
///   0x0D7C3224  [0]
///   0x0D7C3228  [堆指针 0x0DC9A27C]
///
/// 数值编码为 Ruby Fixnum：raw = (value &lt;&lt; 1) | 1，必为奇数。
///
/// 全内存约有 1200 个同构结构（含怪物模板、历史数据），
/// 因此无法只靠结构区分；但 **HP + MP 双值同时匹配时结果全局唯一**。
/// </summary>
public sealed class AddressLocator
{
    private readonly IGameMemory _mem;

    public AddressLocator(IGameMemory mem) => _mem = mem;

    public readonly record struct CharacterAddrs(Int64 HpAddr, Int64 MpAddr, int Mp, int Hp);

    /// <summary>
    /// 扫描所有符合 [MP][HP][0][ptr] 特征的结构。
    /// 区域按 4MB 分块读取，避免单次读超大区域跨页失败。
    /// </summary>
    public List<CharacterAddrs> ScanCharacters()
    {
        var list = new List<CharacterAddrs>();
        var seen = new HashSet<long>();

        foreach (var r in _mem.EnumerateRegions(includeImage: false))
        {
            // 不限制 r.Base >= 0x10000000：实测角色对象就在更低地址段。
            if (r.Type != 0x20000) continue;
            if (r.Size <= 0 || r.Size > 256L * 1024 * 1024) continue;

            long off = 0;
            while (off < r.Size)
            {
                int want = (int)Math.Min(4 * 1024 * 1024, r.Size - off);
                int readLen = (int)Math.Min(want + 16, r.Size - off);   // 多读，防结构跨界
                if (!_mem.TryRead(r.Base + off, readLen, out var buf)) { off += want; continue; }

                for (int i = 0; i <= buf.Length - 16; i += 4)
                {
                    uint mpRaw = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i));
                    uint hpRaw = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i + 4));
                    uint pad = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i + 8));
                    uint ptr = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i + 12));

                    if ((mpRaw & 1) != 1 || (hpRaw & 1) != 1) continue;

                    int mp = (int)(mpRaw >> 1);
                    int hp = (int)(hpRaw >> 1);
                    if (mp is < 0 or > 99_999) continue;
                    if (hp is < 1 or > 999_999) continue;
                    if (pad != 0) continue;
                    if (ptr < 0x03000000 || ptr >= 0x20000000 || (ptr & 3) != 0) continue;

                    long hpAddr = r.Base + off + i + 4;
                    if (!seen.Add(hpAddr)) continue;   // 块重叠去重
                    list.Add(new CharacterAddrs(hpAddr, r.Base + off + i, mp, hp));
                }
                off += want;
            }
        }
        return list;
    }

    /// <summary>
    /// 按当前显示值定位玩家角色。
    ///
    /// 提供 MP 时用双值匹配（实测唯一）；只给 HP 时退化为单值 + MP>0 优先。
    /// </summary>
    public CharacterAddrs? FindCharacter(int currentHp, int? currentMp = null)
    {
        var all = ScanCharacters();

        if (currentMp is { } wantMp)
        {
            var both = all.Where(c => c.Hp == currentHp && c.Mp == wantMp).ToList();
            if (both.Count > 0) return both.OrderBy(c => c.HpAddr).First();
            return null;
        }

        var matches = all.Where(c => c.Hp == currentHp).ToList();
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1)
        {
            // 怪物模板通常 MP=0，优先 MP>0
            var withMp = matches.Where(c => c.Mp > 0).ToList();
            return (withMp.Count > 0 ? withMp : matches).OrderBy(c => c.HpAddr).First();
        }
        return null;
    }
}
