using System;
using System.IO;

namespace BlackSoulsTrainer;

/// <summary>
/// 轻量错误日志。
///
/// 读取游戏内存、解析存档属于"失败是常态"的操作——
/// 进程退出、地址失效、菜单未打开都会导致读取失败，
/// 这些情况不该弹窗打断用户，但也不能完全静默。
///
/// 因此统一写入程序目录下的 trainer-errors.log：
///   · 不打扰界面
///   · 排查问题时能查到现场
///   · 单次会话上限 200 条，防止刷爆磁盘
/// </summary>
internal static class ErrorLog
{
    private const int MaxEntries = 200;
    private static int _count;
    private static readonly object _lock = new();

    /// <summary>记录一条带上下文的异常。</summary>
    public static void Write(string where, Exception ex)
    {
        lock (_lock)
        {
            if (_count >= MaxEntries) return;
            _count++;

            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "trainer-errors.log");
                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}";
                File.AppendAllText(path, line);
            }
            catch
            {
                // 日志写入本身失败时只能放弃——绝不能因为记日志而崩溃
            }
        }
    }
}
