using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BlackSoulsTrainer;

/// <summary>
/// 读取 RPG Maker VX Ace 存档（rvdata2）中的物品清单。
///
/// ================== 存档格式 ==================
/// 文件由**多个串联的 Ruby Marshal 4.8 流**组成，每个流以 04 08 开头。
///
///   流 #0   characters, playtime_s
///   流 #1   system, timer, message, switches, variables, self_switches,
///           actors, party, troop, map, player     ← 游戏状态在这
///
/// 目标路径：流 #1 → party → @items → Hash{ID => 数量}
///
/// ================== 实测数据（Save02）==================
///   @items  = {1=>1, 3=>34, 4=>1, 6=>3, 14=>1, 16=>20, 18=>1,
///              24=>1, 26=>2, 31=>1, 33=>1, 47=>2, 49=>2, 181=>1}
///   @armors = {77=>1}
///   @gold   = 99419
/// </summary>
public sealed class SaveReader
{
    private readonly byte[] _buf;
    private int _pos;
    private readonly List<string> _symbols = new();
    private readonly List<object?> _objects = new();

    private SaveReader(byte[] buf) => _buf = buf;

    /// <summary>
    /// 从存档文件读取物品清单 (ID, 数量) 与金钱。
    /// 失败时返回空列表，调用方应退回启发式定位。
    /// </summary>
    public static (List<(int Id, int Qty)> Items, int Gold, int Steps, int MenuActorId) ReadParty(string savePath)
    {
        var empty = (new List<(int, int)>(), 0, 0, 0);
        try
        {
            if (!File.Exists(savePath)) return empty;
            var buf = File.ReadAllBytes(savePath);

            // 找所有流起点
            var starts = new List<int>();
            for (int i = 0; i < buf.Length - 1; i++)
                if (buf[i] == 0x04 && buf[i + 1] == 0x08) starts.Add(i);

            foreach (int start in starts)
            {
                var r = new SaveReader(buf) { };
                r._pos = start + 2;
                try
                {
                    var root = r.ReadValue(0);
                    if (root is Dictionary<string, object?> dict && dict.ContainsKey("party"))
                    {
                        if (dict["party"] is Dictionary<string, object?> party)
                        {
                            var items = ReadBagHash(party, "@items");
                            int gold = 0, steps = 0, menuActor = 0;
                            if (party.TryGetValue("@gold", out var g) && g is long gl) gold = (int)gl;
                            if (party.TryGetValue("@steps", out var st) && st is long sl) steps = (int)sl;
                            if (party.TryGetValue("@menu_actor_id", out var ma) && ma is long ml) menuActor = (int)ml;
                            return (items, gold, steps, menuActor);
                        }
                    }
                }
                catch { /* 这个流解析失败，试下一个 */ }
            }
        }
        catch (Exception ex) { ErrorLog.Write("存档流解析（ReadParty 外层）", ex); }
        return empty;
    }

    /// <summary>角色基础属性（来自存档 Game_Actor）。</summary>
    public readonly record struct ActorStat(int ActorId, int ClassId, int Level, int[] ParamPlus, int Exp, int[] Equips);

    /// <summary>
    /// 读取存档中所有角色的等级、职业与 param_plus。
    /// param_plus = [MHP加成, MMP加成, ATK, DEF, MAT, MDF, AGI, LUK]
    /// </summary>
    public static List<ActorStat> ReadActorStats(string savePath)
    {
        var result = new List<ActorStat>();
        try
        {
            if (!File.Exists(savePath)) return result;
            var buf = File.ReadAllBytes(savePath);

            var starts = new List<int>();
            for (int i = 0; i < buf.Length - 1; i++)
                if (buf[i] == 0x04 && buf[i + 1] == 0x08) starts.Add(i);

            foreach (int start in starts)
            {
                var r = new SaveReader(buf);
                r._pos = start + 2;
                try
                {
                    var root = r.ReadValue(0);
                    if (root is not Dictionary<string, object?> dict) continue;
                    if (!dict.TryGetValue("actors", out var actorsObj)) continue;
                    if (actorsObj is not Dictionary<string, object?> actorsD) continue;
                    if (!actorsD.TryGetValue("@data", out var dataObj)) continue;
                    if (dataObj is not List<object?> dataArr) continue;

                    foreach (var item in dataArr)
                    {
                        if (item is not Dictionary<string, object?> a) continue;

                        int actorId = a.TryGetValue("@actor_id", out var v1) && v1 is long l1 ? (int)l1 : 0;
                        int classId = a.TryGetValue("@class_id", out var v2) && v2 is long l2 ? (int)l2 : 0;
                        int level = a.TryGetValue("@level", out var v3) && v3 is long l3 ? (int)l3 : 0;
                        if (actorId <= 0) continue;

                        var pp = new int[8];
                        if (a.TryGetValue("@param_plus", out var ppObj))
                        {
                            if (ppObj is List<object?> ppList)
                            {
                                for (int k = 0; k < 8 && k < ppList.Count; k++)
                                    if (ppList[k] is long pl) pp[k] = (int)pl;
                            }
                            else if (ppObj is Dictionary<string, object?> ppD)
                            {
                                for (int k = 0; k < 8; k++)
                                    if (ppD.TryGetValue(k.ToString(), out var pv) && pv is long pl)
                                        pp[k] = (int)pl;
                            }
                        }
                        // @exp 是 Hash：{ 职业ID => 累计经验 }
                        int exp = 0;
                        if (a.TryGetValue("@exp", out var expObj) &&
                            expObj is Dictionary<string, object?> expD)
                        {
                            if (expD.TryGetValue(classId.ToString(), out var ev) && ev is long el)
                                exp = (int)el;
                        }
                        // @equips 是 8 个 Game_BaseItem，每个有 @item_id
                        var equips = new List<int>();
                        if (a.TryGetValue("@equips", out var eqObj) && eqObj is List<object?> eqList)
                        {
                            foreach (var slot in eqList)
                            {
                                equips.Add(slot is Dictionary<string, object?> sd &&
                                    sd.TryGetValue("@item_id", out var iv) && iv is long id && id is > 0 and <= int.MaxValue
                                    ? (int)id : 0);
                            }
                        }

                        result.Add(new ActorStat(actorId, classId, level, pp, exp, equips.ToArray()));
                    }
                    if (result.Count > 0) return result;
                }
                catch (Exception ex) { ErrorLog.Write("角色属性流解析", ex); }
            }
        }
        catch (Exception ex) { ErrorLog.Write("角色属性读取外层", ex); }
        return result;
    }

    private static List<(int Id, int Qty)> ReadBagHash(Dictionary<string, object?> party, string key)
    {
        var list = new List<(int, int)>();
        if (!party.TryGetValue(key, out var v) || v is not Dictionary<string, object?> h) return list;

        foreach (var (k, val) in h)
        {
            if (!int.TryParse(k, out int id)) continue;
            if (val is long qty && qty > 0) list.Add((id, (int)qty));
        }
        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return list;
    }

    // ───────── Marshal 解析 ─────────

    private byte Rb() => _pos < _buf.Length ? _buf[_pos++] : throw new EndOfStreamException();

    private int Rl()
    {
        byte c = Rb();
        if (c == 0) return 0;
        int Le(int k) { int v = 0; for (int i = 0; i < k; i++) v += Rb() << (8 * i); return v; }
        int LeNeg(int k) { int v = 0; for (int i = 0; i < k; i++) v += Rb() << (8 * i); return v - (1 << (8 * k)); }
        return c switch
        {
            1 => Le(1),
            2 => Le(2),
            3 => Le(3),
            4 => Le(4),
            0xff => LeNeg(1),
            0xfe => LeNeg(2),
            0xfd => LeNeg(3),
            0xfc => LeNeg(4),
            _ => (sbyte)c > 0 ? (sbyte)c - 5 : (sbyte)c + 5
        };
    }

    private byte[] Rbytes(int n)
    {
        if (_pos + n > _buf.Length) throw new EndOfStreamException();
        var b = _buf.AsSpan(_pos, n).ToArray();
        _pos += n;
        return b;
    }

    private string Rsym()
    {
        byte c = Rb();
        if (c == 0x3a) { var len = Rl(); var s = Encoding.UTF8.GetString(Rbytes(len)); _symbols.Add(s); return s; }
        if (c == 0x3b) return _symbols[Rl()];
        throw new InvalidDataException($"sym expected, got 0x{c:X}");
    }

    private object? ReadValue(int depth)
    {
        if (depth > 500) throw new InvalidDataException("depth");
        byte t = Rb();
        switch (t)
        {
            case 0x30: return null;
            case 0x54: return true;
            case 0x46: return false;
            case 0x69: return (long)Rl();
            case 0x3a: case 0x3b: _pos--; return Rsym();
            case 0x22: { var len = Rl(); var s = Encoding.UTF8.GetString(Rbytes(len)); _objects.Add(s); return s; }
            case 0x5b:
                {
                    int n = Rl(); var arr = new List<object?>();
                    _objects.Add(arr);
                    for (int i = 0; i < n; i++) arr.Add(ReadValue(depth + 1));
                    return arr;
                }
            case 0x7b:
                {
                    int n = Rl(); var h = new Dictionary<string, object?>();
                    _objects.Add(h);
                    for (int i = 0; i < n; i++)
                    {
                        var k = ReadValue(depth + 1);
                        var v = ReadValue(depth + 1);
                        h[Convert.ToString(k) ?? ""] = v;
                    }
                    return h;
                }
            case 0x63: { var len = Rl(); var s = Encoding.UTF8.GetString(Rbytes(len)); var o = new Dictionary<string, object?> { ["__class"] = s }; _objects.Add(o); return o; }
            case 0x6d: { var len = Rl(); var s = Encoding.UTF8.GetString(Rbytes(len)); var o = new Dictionary<string, object?> { ["__module"] = s }; _objects.Add(o); return o; }
            case 0x6c: { Rb(); var sgn = Rl(); int cnt = (sgn + 1) >> 1; var bs = Rbytes(cnt); long v = 0; for (int i = cnt - 1; i >= 0; i--) v = (v << 8) | bs[i]; return v; }
            case 0x64: { var len = Rl(); return double.TryParse(Encoding.Latin1.GetString(Rbytes(len)), out var d) ? d : 0.0; }
            case 0x49:
                {
                    var val = ReadValue(depth + 1);
                    int n = Rl();
                    var ivars = new Dictionary<string, object?>();
                    var holder = new Dictionary<string, object?> { ["__ivar"] = ivars, ["__base"] = val };
                    _objects.Add(holder);
                    for (int i = 0; i < n; i++) { var name = Rsym(); ivars[name] = ReadValue(depth + 1); }
                    return holder;
                }
            case 0x6f:
                {
                    var cls = Rsym(); int n = Rl();
                    var o = new Dictionary<string, object?> { ["__class"] = cls };
                    _objects.Add(o);
                    for (int i = 0; i < n; i++) { var name = Rsym(); o[name] = ReadValue(depth + 1); }
                    return o;
                }
            case 0x75: { var cls = Rsym(); var len = Rl(); var o = new Dictionary<string, object?> { ["__class"] = cls, ["__dump"] = Rbytes(len) }; _objects.Add(o); return o; }
            case 0x55: { var cls = Rsym(); var data = ReadValue(depth + 1); var o = new Dictionary<string, object?> { ["__class"] = cls, ["__data"] = data }; _objects.Add(o); return o; }
            case 0x40: return _objects[Rl()];
            case 0x66: { var len = Rl(); return double.TryParse(Encoding.Latin1.GetString(Rbytes(len)), out var d) ? d : 0.0; }
            default: throw new InvalidDataException($"type 0x{t:X} @{_pos - 1}");
        }
    }
}