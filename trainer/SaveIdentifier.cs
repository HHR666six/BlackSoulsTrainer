using System;
using System.Collections.Generic;
using System.Linq;
using BlackSoulsTrainer;

/// <summary>
/// 存档识别（内容匹配版）—— 不依赖 Game_Party 结构，直接比对物品清单。
///
/// ================== 核心思路 ==================
/// 不同存档的物品清单差异很大：
///   Save01: 11 项   {3:40, 6:4, 14:1, 16:1, 24:1, 26:2, 31:1, 33:1, 47:2, 49:2, 181:1}
///   Save02: 24 项   {1:2, 3:43, 4:1, 6:4, 9:1, 12:2, 14:4, ...}
///
/// 游戏当前加载哪个存档，其物品清单就会在内存中精确存在。
/// 因此：**用每个存档的清单去内存匹配，命中率最高的就是当前存档。**
///
/// 这比"读 Game_Party 步数再比对"可靠得多，因为：
///   · 不依赖 Game_Party 的内存布局（每次启动 GC 会搬移）
///   · 不依赖存档时间戳
///   · 直接用最终目标（物品清单）做判据
/// </summary>
public static class SaveIdentifier
{
    public sealed record Candidate(string Path, string Name, List<(int Id, int Qty)> Items,
                                   int Gold, int Matched, int Total)
    {
        public List<BagLocatorV2.Entry> Entries { get; init; } = new();
        public int Score => Total == 0 ? 0 : Matched * 100 / Total;
    }

    /// <summary>
    /// 遍历所有存档，用各自物品清单在内存中匹配，返回命中率排序的候选。
    /// </summary>
    public static List<Candidate> Identify(IGameMemory mem, IEnumerable<string> savePaths)
    {
        var bag = new BagLocatorV2(mem);
        var results = new List<Candidate>();

        var saves = savePaths.Select(path => (Path: path, Party: SaveReader.ReadParty(path)))
            .Where(save => save.Party.Items.Count > 0).ToList();
        var matches = bag.FindBySaves(saves.Select(save =>
            (IReadOnlyList<(int Id, int Qty)>)save.Party.Items).ToList());
        for (int i = 0; i < saves.Count; i++)
        {
            var save = saves[i];
            results.Add(new Candidate(save.Path, System.IO.Path.GetFileName(save.Path),
                save.Party.Items, save.Party.Gold, matches[i].Count, save.Party.Items.Count)
                { Entries = matches[i] });
        }

        return results.OrderByDescending(c => c.Score).ThenByDescending(c => c.Matched).ToList();
    }
}
