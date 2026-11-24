using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BlackSoulsTrainer;

/// <summary>
/// 物品名称解析：内嵌从游戏归档提取的 340 项非空名称，
/// 用户手动命名的条目优先级最高。
///
/// 数据来源链路：
///   Game.rgss3a → RGSSAD v3 解密 → Data\Items.rvdata2 → Marshal 解析
///   → 412 个 RPG::Item 对象 → @name 字段
/// </summary>
public sealed class ItemNames
{
    private readonly Dictionary<int, string> _custom = new();
    private readonly string _path;

    public ItemNames(string path)
    {
        _path = path;
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            foreach (var line in File.ReadAllLines(_path))
            {
                var idx = line.IndexOf('=');
                if (idx <= 0) continue;
                if (int.TryParse(line[..idx], out int id))
                {
                    var name = line[(idx + 1)..].Trim();
                    // 忽略早期自动生成的无意义条目（形如 "物品77"）
                    if (name.Length > 0 && !name.StartsWith("物品#") && !name.StartsWith("物品"))
                        _custom[id] = name;
                }
            }
        }
        catch (Exception ex) { ErrorLog.Write("读取物品名称文件", ex); }
    }

    /// <summary>取物品名：用户自定义 → 内嵌完整表 → 兜底。</summary>
    public string NameOf(int id) => NameOf(id, ItemTable.NameOf(id));

    internal string NameOf(int id, string fallback)
        => _custom.TryGetValue(id, out var name) ? name : fallback;

    public void SetName(int id, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        _custom[id] = name.Trim();
        try { File.WriteAllLines(_path, _custom.Select(kv => $"{kv.Key}={kv.Value}")); }
        catch (Exception ex) { ErrorLog.Write("保存物品名称文件", ex); }
    }

}
