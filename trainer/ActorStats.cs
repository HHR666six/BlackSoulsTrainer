using System.Collections.Generic;

namespace BlackSoulsTrainer;

/// <summary>
/// 角色属性与经验计算。
///
/// ================== 数据来源（全部解析自游戏文件）==================
/// Classes.rvdata2：
///   · @params     属性成长表（8 项 × 100 级，int16）
///   · @exp_params 经验曲线参数 [base, extra, accA, accB]
/// Weapons.rvdata2 / Armors.rvdata2：
///   · @params     装备属性加成（8 项）
///   · @wtype_id / @etype_id  装备类型（对应 System 的 @weapon_types / @armor_types）
/// 存档 Save*.rvdata2（Game_Actor）：
///   · @level / @exp / @param_plus / @equips
///
/// ================== 属性三来源（实测确认）==================
/// 最终属性 = 职业成长表[等级]
///          + @param_plus[i]        （升级 + 使用道具共同累积）
///          + Σ 装备加成[i]          （槽 0 查武器表，其余槽查护甲表）
///
/// ================== 装备槽布局 ==================
/// 存档 @equips 是 8 元素数组，实际使用的槽位：
///   槽 0       武器
///   槽 3       身体（衣服/护甲）
///   槽 4..7    戒指（4 个）
///   槽 1、2    空置
///
/// 查表规则：槽 0 用 Weapons 表，其余用 Armors 表。
/// （武器与护甲 ID 空间独立，同一 ID 在两表含义不同，
///   例如 ID 101 在武器表是「骑士之剑」，在护甲表是「错乱防止戒指」）
///
/// 实测校验（玩家 Lv7 职业1，槽0=101 槽3=59 槽4=90 槽5=124）：
///   ATK = 25 + 6 + 18 = 49  ✓
///   DEF = 25 + 6 + 10(骑士之剑) + 5(黑之布) = 46  ✓
///   MAT = 20 + 12 = 32  ✓
///   MDF = 19 + 3 + 10 = 32  ✓
///   AGI = 58 + 6 = 64  ✓
///   LUK = 25 + 3 = 28  ✓
/// </summary>
public static class ActorStats
{
    public const int Mhp = 0, Mmp = 1, Atk = 2, Def = 3, Mat = 4, Mdf = 5, Agi = 6, Luk = 7;

    /// <summary>取职业某一级的基础能力值。</summary>
    internal static int? BaseParam(int classId, int paramIndex, int level)
    {
        if (paramIndex is < 0 or > 7) return null;
        if (!ClassTable.Params.TryGetValue(classId, out var table)) return null;
        if (level < 0 || level >= table[paramIndex].Length) return null;
        return table[paramIndex][level];
    }

    public static int? MaxHp(int classId, int level, int paramPlusMhp)
        => BaseParam(classId, Mhp, level) is int b ? b + paramPlusMhp : null;

    public static int? MaxMp(int classId, int level, int paramPlusMmp)
        => BaseParam(classId, Mmp, level) is int b ? b + paramPlusMmp : null;

    /// <summary>
    /// 完整属性 = 职业基础 + param_plus + Σ装备加成。
    /// </summary>
    /// <param name="equips">按槽位顺序的装备 ID（槽 0 查武器表，其余查护甲表）</param>
    public static int? FullParam(int classId, int paramIndex, int level, int paramPlus, int[]? equips)
    {
        if (BaseParam(classId, paramIndex, level) is not int baseV) return null;

        int total = baseV + paramPlus;
        if (equips is not null)
        {
            for (int slot = 0; slot < equips.Length; slot++)
            {
                int id = equips[slot];
                if (id <= 0) continue;
                var table = slot == 0 ? EquipTable.Weapons : EquipTable.Armors;
                if (table.TryGetValue(id, out var p) && paramIndex < p.Length)
                    total += p[paramIndex];
            }
        }
        return total;
    }

    internal const int ParameterRate = 21, ExtraParameter = 22, SpecialParameter = 23;
    internal static readonly (string Name, int Code, int Index)[] CombatRates =
    [
        ("命中率", ExtraParameter, 0),
        ("回避率", ExtraParameter, 1),
        ("暴击率", ExtraParameter, 2),
        ("魔法回避率", ExtraParameter, 4),
        ("反击率", ExtraParameter, 6),
        ("HP再生率", ExtraParameter, 7),
        ("MP再生率", ExtraParameter, 8),
        ("防御效果", SpecialParameter, 1),
        ("MP消费", SpecialParameter, 4)
    ];

    internal readonly record struct Parameter(double Base, int Bonus, int EquipBonus, double Rate,
        int Minimum, int Maximum, int Adjustment = 0)
    {
        internal int Value => Evaluate(Bonus);

        private int Evaluate(int bonus)
            => (int)Math.Max(Minimum, Math.Min(Maximum, (Base + ((long)bonus + EquipBonus)) * Rate)) + Adjustment;

        internal (int Bonus, int Value) ClosestTo(int target)
        {
            int current = Value;
            if (target == current || Rate == 0) return (Bonus, current);

            int valueDirection = target > current ? 1 : -1;
            int step = Rate > 0 ? valueDirection : -valueDirection;
            int endpoint = step > 0 ? GameMemory.MaxFixnum : GameMemory.MinFixnum;
            int endValue = Evaluate(endpoint);
            int goal = Math.Clamp(target, Math.Min(current, endValue), Math.Max(current, endValue));
            if (goal == current) return (Bonus, current);

            long distance = FindFirst(goal, step, valueDirection, Math.Abs((long)endpoint - Bonus));
            int before = Evaluate(BonusAt(distance - 1, step));
            int after = Evaluate(BonusAt(distance, step));
            if (Math.Abs((long)before - goal) <= Math.Abs((long)after - goal))
                distance = FindFirst(before, step, valueDirection, distance - 1);
            int bonus = BonusAt(distance, step);
            return (bonus, Evaluate(bonus));
        }

        // Search from the existing bonus so reaching a cap uses the smallest possible change.
        private long FindFirst(int goal, int step, int valueDirection, long high)
        {
            long low = 0;
            while (low < high)
            {
                long mid = low + (high - low) / 2;
                if (valueDirection * ((long)Evaluate(BonusAt(mid, step)) - goal) >= 0)
                    high = mid;
                else
                    low = mid + 1;
            }
            return low;
        }

        private int BonusAt(long distance, int step) => (int)(Bonus + distance * step);
    }

    internal static Parameter CreateParameter(int index, int level, int currentBase, int previousBase, int bonus,
        int equipBonus, int overLevelRate, double rate, int buff, int limitIncrease)
    {
        int cap = index switch { Mhp => 999_999, Mmp => 99_999, _ => 9999 };
        int min = index == Mmp ? 0 : 1;
        double growth = level > 99
            ? Math.Truncate((currentBase - previousBase) * (level - 99.0) * 1.05 * (overLevelRate / 100.0))
            : 0;
        return new Parameter(currentBase + growth, bonus, equipBonus, rate * (1.0 + buff * 0.25),
            min, cap + limitIncrease);
    }

    internal static long? ExperienceForLevel(int level, int[] curve, long correction)
    {
        int basis = curve[0], extra = curve[1], acceleration = curve[2], divisor = curve[3];
        if (level < 1 || divisor <= 0) return null;
        double value = basis * Math.Pow(level - 1, 0.9 + acceleration / 250.0) * level * (level + 1.0)
            / (6 + (double)level * level / 50 / divisor) + (level - 1.0) * extra;
        value = Math.Round(value, MidpointRounding.AwayFromZero) + correction;
        return value is >= 0 and < long.MaxValue ? (long)value : null;
    }
}
