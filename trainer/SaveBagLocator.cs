using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BlackSoulsTrainer;

/// <summary>
/// 存档驱动的背包定位编排层。
///
/// ================== 核心问题 ==================
/// 游戏可能有多个存档，内容差异很大：
///   Save01: gold=0    steps=1939  11 项物品
///   Save02: gold=195  steps=4285  24 项物品
///
/// 按文件修改时间挑"最新存档"是错的——玩家可能正加载旧存档。
/// 按 Game_Party 步数比对也不可靠——内存布局每次启动都会变。
///
/// ================== 解决方案 ==================
/// 用**最终目标本身**做判据：把每个存档的物品清单拿去内存匹配，
/// 命中率最高的那个就是游戏当前加载的存档。
///
/// 这同时解决了"识别存档"和"定位背包"两件事：
/// 选中的候选已经带有定位好的条目地址。
/// </summary>
public sealed class SaveBagLocator
{
    private readonly IGameMemory _mem;
    private readonly string _gameDir;

    /// <param name="gameDir">游戏根目录（存档 Save*.rvdata2 直接放在这里）</param>
    public SaveBagLocator(IGameMemory mem, string gameDir)
    {
        _mem = mem;
        _gameDir = gameDir;
    }

    public sealed record Result(
        List<(int Id, int Qty)> Items,
        int Gold,
        List<BagLocatorV2.Entry> Entries,
        string Source);

    /// <summary>所有候选存档文件路径。</summary>
    public List<string> SaveFiles()
    {
        var list = new List<string>();
        foreach (var dir in new[] { _gameDir, Path.Combine(_gameDir, "Save") })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                list.AddRange(Directory.GetFiles(dir, "Save*.rvdata2"));
            }
            catch (Exception ex) { ErrorLog.Write("查找存档目录", ex); }
        }
        return list.Distinct().ToList();
    }

    public List<SaveIdentifier.Candidate> Candidates { get; private set; } = new();

    public Result Locate()
    {
        var bagLocator = new BagLocatorV2(_mem);
        var saves = SaveFiles();

        if (saves.Count == 0)
            return Fallback(bagLocator, "未找到存档文件");

        // 用物品清单匹配度识别当前存档
        var candidates = Candidates = SaveIdentifier.Identify(_mem, saves);
        if (candidates.Count == 0)
            return Fallback(bagLocator, "存档解析失败");

        var best = candidates[0];

        // 命中率太低说明存档与内存状态脱节（例如存档后继续玩了很久、
        // 或物品大量变动），此时退回启发式更安全。
        if (best.Score < 50)
        {
            // 仍然尝试用最佳候选，但标注可信度
            var entries0 = best.Entries;
            if (entries0.Count > 0)
                return new Result(best.Items, best.Gold, entries0,
                    $"{best.Name}（仅匹配 {best.Matched}/{best.Total}，可能已过期）");
            return Fallback(bagLocator, "存档与内存状态差异过大");
        }

        var entries = best.Entries;
        return new Result(best.Items, best.Gold, entries,
            entries.Count >= best.Total
                ? $"{best.Name}（全部 {best.Total} 项匹配）"
                : $"{best.Name}（{entries.Count}/{best.Total} 项匹配）");
    }

    private Result Fallback(BagLocatorV2 locator, string reason)
    {
        var items = locator.FindByClosure();
        return new Result(
            items.Select(e => (e.ItemId, e.Qty)).ToList(),
            0,
            items,
            $"启发式（{reason}）");
    }
}
