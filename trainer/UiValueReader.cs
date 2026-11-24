using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace BlackSoulsTrainer;

/// <summary>
/// 从游戏内存的 UI 文本对象读取 HP/MP 与经验的显示值。
///
/// ================== 实测对象结构（32 字节）==================
///   +0x00  hash      高熵随机值
///   +0x04  klass     0x80xxxxxx
///   +0x08  type      对象类型（Fixnum）
///   +0x0C  y         屏幕 Y 坐标（Fixnum）
///   +0x10  w         宽（Fixnum）
///   +0x14  h         高（Fixnum）
///   +0x18  value     显示的数字（Fixnum）   ← 读这个
///   +0x1C  [2]       类型标记
///
/// ================== 实测类型编号（已验证）==================
///   260 = 当前值（HP 或 MP）
///   310 = 最大值（HP 或 MP）
///   304 = 经验数值
///
/// 实测样本（Lv8，游戏内显示 HP 774/826  MP 122/128）：
///   0x0D8EB970  type=310 y=36 val=826   最大HP
///   0x0D8EBB30  type=260 y=36 val=774   当前HP
///   0x0D8EBAB0  type=260 y=60 val=122   当前MP
///   0x0D8EBD90  type=310 y=60 val=128   最大MP
///
/// 同一行（y 相同）的 260/310 配对即为 当前值/最大值。
/// 注意：type=310 是**最大值**，type=260 是**当前值**——与直觉相反。
///
/// ================== 局限 ==================
/// 这些对象只在角色菜单打开时存在。菜单关闭后需退回存档+公式计算。
/// </summary>
public sealed class UiValueReader
{
    private readonly IGameMemory _mem;

    private const int TypeCur = 260;   // 当前值
    private const int TypeMax = 310;   // 最大值
    private const int TypeExp = 304;   // 经验文本

    public readonly record struct TextObject(long Addr, int Type, int Y, int W, int H, int Value);

    public readonly record struct HpMpDisplay(
        int CurHp, int MaxHp, int CurMp, int MaxMp, int ExpCur, int ExpNext)
    {
        public bool HasHpMp => MaxHp > 0;
    }

    public UiValueReader(IGameMemory mem) => _mem = mem;

    /// <summary>扫描所有符合 UI 文本对象特征的结构。</summary>
    public List<TextObject> Scan()
    {
        var list = new List<TextObject>();
        int r2 = GameMemory.EncodeFixnum(2);

        foreach (var r in _mem.EnumerateRegions(includeImage: false))
        {
            if (r.Type != 0x20000 || r.Size <= 0 || r.Size > 256L * 1024 * 1024) continue;

            long off = 0;
            while (off < r.Size)
            {
                int slice = (int)Math.Min(8 * 1024 * 1024, r.Size - off);
                int length = (int)Math.Min(slice + 28L, r.Size - off);
                if (!_mem.TryRead(r.Base + off, length, out var buf)) { off += slice; continue; }

                for (int i = 0; i < slice && i <= buf.Length - 32; i += 4)
                {
                    // 尾部标记必须是 Fixnum 2
                    if (BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x1C)) != r2) continue;

                    // hash 必须高熵，排除误匹配
                    uint hash = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i));
                    if (hash < 0x0100_0000) continue;
                    if (hash < 0x2000_0000 && (hash & 3) == 0) continue;

                    int typeRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x08));
                    int yRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x0C));
                    int wRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x10));
                    int hRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x14));
                    int vRaw = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i + 0x18));

                    if ((typeRaw & 1) != 1 || (yRaw & 1) != 1) continue;
                    if ((wRaw & 1) != 1 || (hRaw & 1) != 1 || (vRaw & 1) != 1) continue;

                    int type = typeRaw >> 1, y = yRaw >> 1;
                    int w = wRaw >> 1, h = hRaw >> 1, val = vRaw >> 1;

                    if (type is < 1 or > 9999) continue;
                    if (y is < 0 or > 4000) continue;
                    if (w is < 0 or > 4000 || h is < 0 or > 500) continue;
                    if (val is < 0 or > 99_999_999) continue;

                    list.Add(new TextObject(r.Base + off + i, type, y, w, h, val));
                }
                off += slice;
            }
        }
        return list;
    }

    /// <summary>
    /// 读取 HP/MP 当前值与最大值。
    ///
    /// 规则：同一 y 行上的 type=310 是当前值，type=260 是最大值。
    /// y 最小的一组是玩家的 HP 行，y 次小的是 MP 行。
    /// </summary>
    public HpMpDisplay Read()
    {
        var objs = Scan();

        // 按 y 分组，收集每行的当前值/最大值
        var rows = new Dictionary<int, (int? cur, int? max)>();
        foreach (var o in objs)
        {
            if (o.Type != TypeCur && o.Type != TypeMax) continue;
            if (!rows.TryGetValue(o.Y, out var row)) row = (null, null);
            // 同 y 行：260 是当前值，310 是最大值
            if (o.Type == TypeCur) row = (o.Value, row.max);
            else if (o.Type == TypeMax) row = (row.cur, o.Value);
            rows[o.Y] = row;
        }

        // 只保留同时有当前值和最大值的行
        var valid = rows
            .Where(kv => kv.Value.cur is not null && kv.Value.max is not null)
            .OrderBy(kv => kv.Key)
            .ToList();

        int curHp = 0, maxHp = 0, curMp = 0, maxMp = 0;
        if (valid.Count >= 2)
        {
            // y 较小的是 HP，较大的是 MP（实测 y=36 HP, y=60 MP）
            curHp = valid[0].Value.cur!.Value;
            maxHp = valid[0].Value.max!.Value;
            curMp = valid[1].Value.cur!.Value;
            maxMp = valid[1].Value.max!.Value;
        }
        else if (valid.Count == 1)
        {
            curHp = valid[0].Value.cur!.Value;
            maxHp = valid[0].Value.max!.Value;
        }

        // 经验：type=304，y 较小的是"现在的经验值"，较大的是"距离下一等级还要"
        var expObjs = objs.Where(o => o.Type == TypeExp)
                          .OrderBy(o => o.Y).ToList();
        int expCur = 0, expNext = 0;
        if (expObjs.Count >= 2) { expCur = expObjs[0].Value; expNext = expObjs[1].Value; }
        else if (expObjs.Count == 1) expCur = expObjs[0].Value;

        return new HpMpDisplay(curHp, maxHp, curMp, maxMp, expCur, expNext);
    }
}
