using System.Diagnostics;

namespace BlackSoulsTrainer;

/// <summary>
/// 主窗口 —— 使用 TableLayoutPanel 做自适应布局。
///
/// ===== 为什么重写布局 =====
/// 之前用硬编码像素坐标（new Point(124, y)），在 PerMonitorV2 DPI 缩放下
/// 会出问题：系统把窗口按 125%/150% 放大时，控件坐标不跟着缩放，
/// 导致标签压住输入框、窗口尺寸错乱。
///
/// 改为 TableLayoutPanel：
///   · 行高列宽用百分比/AutoSize，由 WinForms 按当前 DPI 换算
///   · 控件用 Dock/Anchor，不依赖绝对坐标
///   · 窗口尺寸用 AutoSize，内容决定大小
///
/// ===== 逆向成果（功能部分未变）=====
///   · 数值编码 Ruby Fixnum: raw = (v&lt;&lt;1)|1
///   · HP/MP: MP 紧邻 HP 之前，[MP][HP][0][ptr]，HP+MP 双值匹配全局唯一
///   · 背包: st_table 条目 hash@+0x08/ID@+0x0C/数量@+0x10，内部引用闭环判成员
///   · 灵魂: 值扫描 + 结构校验
/// </summary>
public sealed partial class MainForm : Form
{
    private GameMemory? _mem;
    private bool _busy, _closePending;
    private CancellationTokenSource? _operationCancellation;
    private UiValueReader.HpMpDisplay? _uiSnapshot;
    private List<SaveIdentifier.Candidate>? _identifiedSaves;
    private string? _activeSavePath, _saveDirectoryOverride;
    private readonly Button _btnCancel = new() { Text = "取消扫描", Enabled = false, Width = 90, Height = 32 };
    private readonly Button _btnSaveDir = new() { Text = "存档目录", Width = 90, Height = 32 };
    private long _nextStatsRefresh;
    private AddressLocator? _loc;
    private ItemNames? _names;

    private AddressLocator.CharacterAddrs? _char;
    private List<BagLocatorV2.Entry> _bagItems = new();

    private readonly System.Windows.Forms.Timer _ticker = new() { Interval = 100 };

    // 连接
    private readonly Label _lblStatus = new() { AutoSize = true, Text = "未连接", ForeColor = Color.Firebrick, Anchor = AnchorStyles.Left };
    private readonly Button _btnAttach = new() { Text = "连接游戏", Height = 32, Width = 110, Anchor = AnchorStyles.Left };

    // HP / MP
    private readonly NumericUpDown _numHp = new() { Minimum = 0, Maximum = 9_999_999, Width = 110 };
    private readonly NumericUpDown _numHpSet = new() { Minimum = 0, Maximum = 9_999_999, Width = 110 };
    private readonly NumericUpDown _numMp = new() { Minimum = -1, Value = -1, Maximum = 9_999_999, Width = 110 };      // 当前值（定位提示）
    private readonly NumericUpDown _numMpSet = new() { Minimum = 0, Maximum = 9_999_999, Width = 110 };   // 锁定目标值
    private readonly CheckBox _chkLockHp = new() { Text = "锁定", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly CheckBox _chkLockMp = new() { Text = "锁定", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _lblHpNow = new() { AutoSize = true, Text = "--", Font = new Font("Consolas", 11F, FontStyle.Bold), ForeColor = Color.FromArgb(30, 90, 160), Anchor = AnchorStyles.Left };
    private readonly Label _lblMpNow = new() { AutoSize = true, Text = "--", Font = new Font("Consolas", 11F, FontStyle.Bold), ForeColor = Color.FromArgb(30, 90, 160), Anchor = AnchorStyles.Left };
    private readonly Button _btnLocate = new() { Text = "定位角色", Height = 28, Width = 100, Anchor = AnchorStyles.Left };

    // 角色属性面板
    private readonly Label _lblLevel = new() { AutoSize = true, Text = "--", Font = new Font("Consolas", 10F, FontStyle.Bold), ForeColor = Color.FromArgb(30, 90, 160), Anchor = AnchorStyles.Left };
    private readonly Label _lblExp = new() { AutoSize = true, Text = "--", Font = new Font("Consolas", 9.5F), ForeColor = Color.FromArgb(30, 90, 160), Anchor = AnchorStyles.Left };
    private Label[]? _lblStats;

    // 定位输入行的标签（定位成功后隐藏，只留实时值）
    private Label? _lblHpInput;
    private Label? _lblHpHint;
    private Label? _lblMpInput;

    // 灵魂
    private readonly NumericUpDown _numSoulCur = new() { Minimum = 0, Maximum = 999_999_999, Width = 110 };
    private readonly NumericUpDown _numSoulSet = new() { Minimum = 0, Maximum = 999_999_999, Width = 110, Value = 99999 };
    private readonly Button _btnSoul = new() { Text = "定位并修改", Height = 28, Width = 110, Anchor = AnchorStyles.Left };
    private readonly Label _lblSoulNow = new() { AutoSize = true, Text = "未定位", Font = new Font("Consolas", 10F, FontStyle.Bold), ForeColor = Color.Gray, Anchor = AnchorStyles.Left };

    // 物品
    private readonly ListView _lstItems = new()
    {
        View = View.Details,
        FullRowSelect = true,
        GridLines = false,
        MultiSelect = false,
        BorderStyle = BorderStyle.FixedSingle,
        HideSelection = false,
        Dock = DockStyle.Fill
    };
    private readonly NumericUpDown _numItemSet = new() { Minimum = 0, Maximum = 9999, Width = 96, Value = 99 };
    private readonly Button _btnItemApply = new() { Text = "改数量", Height = 28, Width = 96, Anchor = AnchorStyles.Left };
    private readonly Button _btnItemRefresh = new() { Text = "刷新", Height = 28, Width = 96, Anchor = AnchorStyles.Left };
    private readonly Button _btnRename = new() { Text = "命名", Height = 28, Width = 76, Anchor = AnchorStyles.Left };
    private readonly Button _btnScan = new() { Text = "全页扫描", Height = 28, Width = 100, Anchor = AnchorStyles.Left };
    private readonly Label _lblItemInfo = new() { AutoSize = true, Text = "", ForeColor = Color.Gray, Font = new Font("Microsoft YaHei UI", 8F), Anchor = AnchorStyles.Left };

    public MainForm()
    {
        Text = "BLACK SOULS 修改器";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;      // 关键：让 WinForms 按 DPI 自动缩放
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = Color.FromArgb(245, 245, 245);

        BuildLayout();
        WireEvents();

        // 初始状态：未定位，显示定位输入行
        SetLocateInputVisible(true);
        SetOperationControls(true);
    }

    private void WireEvents()
    {
        _btnAttach.Click += async (_, _) => await RunOperationAsync(Attach);
        _btnSoul.Click += async (_, _) => await RunOperationAsync(DoSoul);
        _btnItemApply.Click += (_, _) => ApplyItem();
        _btnItemRefresh.Click += async (_, _) => await RunOperationAsync(RefreshBag);
        _btnRename.Click += (_, _) => RenameItem();
        _btnScan.Click += async (_, _) => await RunOperationAsync(ScanAllPages);
        _btnLocate.Click += async (_, _) => await RunOperationAsync(OnLocateButton);
        _ticker.Tick += (_, _) => OnTick();
        _btnCancel.Click += (_, _) => _operationCancellation?.Cancel();
        _lstItems.SelectedIndexChanged += (_, _) => UpdateLiveControls();
        WirePortedControls();
        _btnSaveDir.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "选择包含 Save*.rvdata2 的游戏目录", UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            _saveDirectoryOverride = dialog.SelectedPath;
            ResetLocatedState();
            SetStatus("存档目录已更新，请刷新背包并重新定位角色", Color.DarkOrange);
        };
        FormClosing += (_, e) =>
        {
            _ticker.Stop();
            if (!_busy) return;
            e.Cancel = true;
            _closePending = true;
            _operationCancellation?.Cancel();
        };
        FormClosed += (_, _) => { _ticker.Dispose(); _mem?.Dispose(); _headerFont?.Dispose(); };

        // 表头自绘，与内容风格统一
        // 注意：字体必须缓存为字段，不能每次重绘都 new Font——那会造成 GDI 句柄泄漏
        _lstItems.DrawColumnHeader += (_, e) =>
        {
            using var b = new SolidBrush(Color.FromArgb(238, 238, 238));
            e.Graphics.FillRectangle(b, e.Bounds);
            if (e.Header is null) return;
            TextRenderer.DrawText(e.Graphics, e.Header.Text, _headerFont ??= new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                e.Bounds, Color.FromArgb(50, 50, 50),
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        };
    }

    /// <summary>表头字体缓存，避免每次重绘分配新 Font 导致 GDI 句柄泄漏。</summary>
    private Font? _headerFont;

    /// <summary>
    /// 用 TableLayoutPanel 搭建自适应布局。
    /// 所有尺寸交给 WinForms 按 DPI 换算，不出现绝对像素坐标。
    /// </summary>
    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(16, 12, 16, 12),
            AutoSize = false,                   // 由 Dock=Fill 撑满，不要 AutoSize
            GrowStyle = TableLayoutPanelGrowStyle.AddRows
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        // ── 顶部连接区 ──
        var top = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(640, 0), Margin = new Padding(0, 0, 0, 8) };
        top.Controls.Add(_btnAttach);
        top.Controls.Add(_btnSaveDir);
        top.Controls.Add(_btnCancel);
        _lblStatus.Margin = new Padding(12, 8, 0, 0);
        _lblStatus.MaximumSize = new Size(400, 0);
        top.Controls.Add(_lblStatus);
        root.Controls.Add(top);

        // ── HP ──
        root.Controls.Add(SectionLabel("HP"));
        root.Controls.Add(BuildHpMpGrid());

        // ── MP ──
        root.Controls.Add(SectionLabel("MP"));
        root.Controls.Add(BuildMpGrid());

        // ── 灵魂 ──
        root.Controls.Add(SectionLabel("灵魂"));
        root.Controls.Add(BuildSoulGrid());

        // ── 角色属性 ──
        root.Controls.Add(SectionLabel("角色属性"));
        root.Controls.Add(BuildStatsGrid());

        // ── 物品 ──
        root.Controls.Add(SectionLabel("物品（自动识别背包）"));
        var itemPanel = BuildItemPanel();
        root.Controls.Add(itemPanel);

        // ── 说明 ──
        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(620, 0),
            ForeColor = Color.DimGray,
            Font = new Font("Microsoft YaHei UI", 8F),
            Margin = new Padding(0, 8, 0, 0),
            Text = "① 填入游戏里的 HP（MP 填 -1 表示未知，0 表示耗尽）→ 点「连接游戏」或「定位角色」。\r\n" +
                   "② 物品：选中一行 → 填目标数量 →「改数量」。\r\n" +
                   "③ 灵魂：填当前值 →「定位并修改」。"
        };
        root.Controls.Add(hint);

        var overview = new TabPage("角色与背包")
        {
            AutoScroll = true,
            AutoScrollMinSize = new Size(0, 620 * DeviceDpi / 96)
        };
        overview.Controls.Add(root);
        _tabs.TabPages.Add(overview);
        _tabs.TabPages.Add(BuildAttributesTab());
        _tabs.TabPages.Add(BuildCatalogTab());
        Controls.Add(_tabs);

        // 窗口尺寸：按当前 DPI 缩放，并受屏幕可用区域限制。
        // 不用 Form.AutoSize —— 它与 root 的 Dock=Fill 会形成循环依赖。
        AutoSize = false;
        FormBorderStyle = FormBorderStyle.Sizable;   // 允许用户拖动调整
        MaximizeBox = true;

        double scale = DeviceDpi / 96.0;
        int wantW = (int)(680 * scale);
        int wantH = (int)(960 * scale);

        // 屏幕可用区域（已扣除任务栏）。125% 缩放的 1080p 屏可用高度约 1040px，
        // 若直接按 960*1.25=1200 会超出屏幕导致底部按钮看不到。
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, wantW, wantH);
        int w = Math.Min(wantW, wa.Width - 40);
        int h = Math.Min(wantH, wa.Height - 60);

        ClientSize = new Size(w, h);
        MinimumSize = new Size(Math.Min(w, (int)(560 * scale)), Math.Min(h, (int)(480 * scale)));

        // 关键：为 root 建立行样式，最后一行物品区占满剩余高度。
        // 之前没给 root 设 RowStyles，导致 Percent(100) 的子面板被压成最小高度。
        root.RowCount = root.Controls.Count;
        for (int i = 0; i < root.RowCount; i++)
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 找到物品面板所在行（它是倒数第 2 个控件），改为 Percent 100
        root.RowStyles[root.Controls.IndexOf(itemPanel)] = new RowStyle(SizeType.Percent, 100);
    }

    private Label SectionLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
        ForeColor = Color.FromArgb(35, 35, 35),
        Margin = new Padding(0, 12, 0, 4)
    };

    /// <summary>两列网格：标签列自适应，控件列占满剩余。</summary>
    private static TableLayoutPanel NewGrid()
    {
        var g = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return g;
    }

    private static Label AddRow(TableLayoutPanel g, string label, Control ctrl)
    {
        var l = new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(4, 6, 10, 6)
        };
        g.Controls.Add(l);
        ctrl.Anchor = AnchorStyles.Left;
        ctrl.Margin = new Padding(0, 4, 6, 4);
        g.Controls.Add(ctrl);
        return l;
    }

    private Control BuildHpMpGrid()
    {
        var g = NewGrid();

        AddRow(g, "游戏实时", _lblHpNow);

        // 定位输入行：只在"未定位"状态下显示。
        // 定位成功后隐藏，避免与上方实时值形成两个"当前"的歧义。
        _lblHpInput = AddRow(g, "定位输入", _numHp);

        var hintRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 0) };
        _lblHpHint = new Label
        {
            Text = "↑ 填入游戏里看到的 HP，然后点「定位角色」",
            AutoSize = true,
            ForeColor = Color.Gray,
            Font = new Font("Microsoft YaHei UI", 7.5F),
            Margin = new Padding(4, 0, 0, 4)
        };
        hintRow.Controls.Add(_lblHpHint);
        g.Controls.Add(new Label { Text = "", AutoSize = true });
        g.Controls.Add(hintRow);

        var lockRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 3, 0, 0) };
        lockRow.Controls.Add(_numHpSet);
        _chkLockHp.Margin = new Padding(12, 6, 0, 0);
        lockRow.Controls.Add(_chkLockHp);
        _btnLocate.Margin = new Padding(12, 0, 0, 0);
        lockRow.Controls.Add(_btnLocate);

        g.Controls.Add(new Label { Text = "锁定为", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4, 6, 10, 6) });
        g.Controls.Add(lockRow);

        return g;
    }

    private Control BuildMpGrid()
    {
        var g = NewGrid();
        AddRow(g, "游戏实时", _lblMpNow);

        // 与 HP 同理：定位输入行在定位成功后隐藏
        _lblMpInput = AddRow(g, "定位输入", _numMp);

        // 锁定目标值：独立控件，不参与定位
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 3, 0, 0) };
        row.Controls.Add(_numMpSet);
        _chkLockMp.Margin = new Padding(12, 6, 0, 0);
        row.Controls.Add(_chkLockMp);
        g.Controls.Add(new Label { Text = "锁定为", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4, 6, 10, 6) });
        g.Controls.Add(row);

        return g;
    }

    private Control BuildSoulGrid()
    {
        var g = NewGrid();
        AddRow(g, "当前值", _numSoulCur);

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 3, 0, 0) };
        row.Controls.Add(_numSoulSet);
        _btnSoul.Margin = new Padding(12, 0, 0, 0);
        row.Controls.Add(_btnSoul);
        g.Controls.Add(new Label { Text = "目标值", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4, 6, 10, 6) });
        g.Controls.Add(row);

        AddRow(g, "状态", _lblSoulNow);
        return g;
    }

    /// <summary>
    /// 角色属性面板。
    ///
    /// 数据来源（全部解析自游戏归档，非估算）：
    ///   等级 / 经验  ← 存档 Game_Actor 的 @level / @exp
    ///   属性基础值   ← Data\Classes.rvdata2 的 @params 表（8 项 × 100 级）
    ///   属性加成     ← 存档 Game_Actor 的 @param_plus
    ///   升级所需经验 ← Data\Classes.rvdata2 的 @exp_params 按 VX Ace 公式计算
    /// </summary>
    private Control BuildStatsGrid()
    {
        var g = NewGrid();

        AddRow(g, "等级", _lblLevel);
        AddRow(g, "经验", _lblExp);

        // 六项战斗属性排成 2 列 × 3 行
        var grid = new TableLayoutPanel
        {
            ColumnCount = 4,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0)
        };
        string[] names = { "攻击力", "防御力", "魔力", "魔法防御", "速度", "运" };
        _lblStats = new Label[6];
        for (int i = 0; i < 6; i++)
        {
            int col = (i % 2) * 2;
            int rowIdx = i / 2;
            var lbl = new Label
            {
                Text = names[i],
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(4, 4, 8, 4),
                ForeColor = Color.FromArgb(70, 70, 70)
            };
            var val = new Label
            {
                Text = "--",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = new Font("Consolas", 9.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 90, 160),
                Margin = new Padding(0, 4, 24, 4)
            };
            _lblStats[i] = val;
            grid.Controls.Add(lbl, col, rowIdx);
            grid.Controls.Add(val, col + 1, rowIdx);
        }
        g.Controls.Add(new Label { Text = "", AutoSize = true });
        g.Controls.Add(grid);

        return g;
    }

    private Control BuildItemPanel()
    {
        var panel = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = false,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // 列表占满剩余空间
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // 按钮行
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // 信息行

        _lstItems.Columns.Add("ID", 60);
        _lstItems.Columns.Add("物品", 300);
        _lstItems.Columns.Add("数量", 80);
        _lstItems.Columns.Add("地址", 120);
        _lstItems.Margin = new Padding(0);
        panel.Controls.Add(_lstItems, 0, 0);

        var btnRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        btnRow.Controls.Add(new Label { Text = "目标数量", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4, 8, 8, 0) });
        btnRow.Controls.Add(_numItemSet);
        _btnItemApply.Margin = new Padding(8, 2, 0, 0);
        btnRow.Controls.Add(_btnItemApply);
        _btnItemRefresh.Margin = new Padding(8, 2, 0, 0);
        btnRow.Controls.Add(_btnItemRefresh);
        _btnRename.Margin = new Padding(8, 2, 0, 0);
        btnRow.Controls.Add(_btnRename);
        _btnScan.Margin = new Padding(8, 2, 0, 0);
        btnRow.Controls.Add(_btnScan);
        panel.Controls.Add(btnRow, 0, 1);

        _lblItemInfo.Margin = new Padding(4, 6, 0, 0);
        panel.Controls.Add(_lblItemInfo, 0, 2);

        return panel;
    }

    private void SetStatus(string s, Color c) { _lblStatus.Text = s; _lblStatus.ForeColor = c; }


    private async Task Attach()
    {
        _ticker.Stop();
        _liveActors = null;
        _liveParty = null;
        ResetLocatedState();
        _mem?.Dispose();
        int? processId = _inventoryGame is { IsRunning: true } game ? game.ProcessId : null;
        _mem = await Task.Run(() => GameMemory.TryAttach(processId));
        if (_mem is not null) _mem.Cancellation = _operationCancellation?.Token ?? default;
        if (_mem is null) { _loc = null; SetStatus("未找到游戏进程", Color.Firebrick); return; }

        _loc = new AddressLocator(_mem);
        _names = new ItemNames(Path.Combine(AppContext.BaseDirectory, "itemnames.txt"));
        bool live = _mem.ModuleBase != 0;
        _lstItems.Columns[3].Text = live ? "类别" : "地址";
        _numItemSet.Minimum = live ? 1 : 0;
        _numItemSet.Maximum = live ? LivePartyEditor.MaxQuantity : 9999;
        _numSoulSet.Maximum = live ? LivePartyEditor.MaxSouls : 999_999_999;
        _btnSoul.Text = live ? "修改灵魂" : "定位并修改";
        _ticker.Start();

        if (live)
        {
            var ruby = new RgssRuntime(_mem, _mem.ModuleBase);
            _liveActors = new LiveActorReader(ruby);
            _liveParty = new LivePartyEditor(ruby, _liveActors);
            RefreshLive();
            return;
        }

        Cursor = Cursors.WaitCursor;
        try
        {
            await RefreshBag();

            // 兼容模式下使用存档和界面数据作只读定位。
            // 优先自动定位：用存档的等级匹配 Game_Actor 的等级字段，
            // 无需用户填写当前 HP。
            if (await TryAutoLocate())
            {
                var c = _char!.Value;
                SetStatus($"已连接 · 自动定位成功 HP=0x{c.HpAddr:X}（{c.Hp}/{c.Mp}）· 背包 {_bagItems.Count} 项",
                          Color.SeaGreen);
            }
            else
            {
                // 自动定位失败时退回手动输入
                int hp = (int)_numHp.Value;
                if (hp > 0 && await TryLocateCharacter(hp))
                    SetStatus($"已连接 · 角色 HP=0x{_char!.Value.HpAddr:X} · 背包 {_bagItems.Count} 项", Color.SeaGreen);
                else
                {
                    SetLocateInputVisible(true);
                    SetStatus($"已连接 · 背包 {_bagItems.Count} 项。自动定位失败，请填 HP 后点「定位角色」", Color.DarkOrange);
                }
            }
        }
        finally { Cursor = Cursors.Default; }
        if (!_mem.CanWrite) SetStatus("运行库版本未经验证 · 兼容模式（只读）", Color.DarkOrange);
    }

    /// <summary>
    /// 自动定位玩家角色。
    ///
    /// 判据优先级：
    ///   1. 游戏 UI 上显示的 HP/MP 精确值（最可靠，直接精确匹配）
    ///   2. 各存档的角色等级（UI 读不到时）
    ///
    /// 之所以优先用 UI：内存中有大量同等级的残留对象，
    /// 实测按等级会误命中 HP=774 的旧对象，而真实角色是 HP=2636。
    /// </summary>
    private async Task<bool> TryAutoLocate()
    {
        if (_mem is null || _loc is null) return false;

        try
        {
            var auto = new AutoLocator(_mem);

            // ── 1. 用 UI 显示的精确 HP/MP 匹配（最可靠）──
            int? uiHp = null, uiMp = null;
            try
            {
                var ui = await ReadUiAsync();
                if (ui.HasHpMp) { uiHp = ui.CurHp; uiMp = ui.CurMp; }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("UI 读取 HP/MP", ex); }

            if (uiHp is int uh && uh > 0)
            {
                var hit = await Task.Run(() => auto.Locate(0, uh, uiMp));
                if (hit is { } h0)
                {
                    await ApplyAutoHit(h0);
                    return true;
                }
            }

            // ── 2. 用各存档的等级匹配 ──
            var saveLoc = new SaveBagLocator(_mem, FindSaveDir());
            var paths = saveLoc.SaveFiles().OrderBy(path => path == _activeSavePath ? 0 : 1);
            foreach (var savePath in paths)
            {
                var actor = await Task.Run(() => ReadMainActor(savePath));
                if (actor.ActorId == 0) continue;

                var hit = await Task.Run(() => auto.Locate(actor.Level, uiHp, uiMp));
                if (hit is not { } h) continue;

                await ApplyAutoHit(h);
                return true;
            }

            // ── 3. 启发式兜底 ──
            if (uiHp is not null) return false;
            if (await Task.Run(auto.LocateHeuristic) is { } hh)
            {
                await ApplyAutoHit(hh);
                return true;
            }
            return false;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    /// <summary>应用自动定位结果并刷新各项显示。</summary>
    private async Task ApplyAutoHit(AutoLocator.Candidate h)
    {
        _char = new AddressLocator.CharacterAddrs(h.HpAddr, h.MpAddr, h.Mp, h.Hp);
        _numHpSet.Value = Math.Min(_numHpSet.Maximum, h.Hp);
        _numMpSet.Value = Math.Min(_numMpSet.Maximum, h.Mp);
        _numHp.Value = Math.Min(_numHp.Maximum, h.Hp);
        _numMp.Value = Math.Min(_numMp.Maximum, h.Mp);

        _party = null;   // 切换存档后旧的 Game_Party 位置失效
        await ComputeMaxStats();
        await RefreshSoul();
        SetLocateInputVisible(false);
    }

    /// <summary>
    /// 按当前输入的 HP（+可选 MP）定位角色，并同步各输入框。成功返回 true。
    ///
    /// 精确定位失败时，会用附近数值做容差重试——因为玩家填的可能是
    /// 几秒前的血量，期间已经被怪物打掉一些。
    /// </summary>
    private async Task<bool> TryLocateCharacter(int hp)
    {
        if (_loc is null) return false;

        int? mpHint = (int)_numMp.Value >= 0 ? (int)_numMp.Value : null;

        // 1. 精确匹配
        _char = await Task.Run(() => _loc.FindCharacter(hp, mpHint));

        // 2. 容差重试（HP 在 ±5% 内浮动视为同一角色）
        if (_char is null)
        {
            var all = await Task.Run(_loc.ScanCharacters);
            int tol = Math.Max(5, hp / 20);
            var near = all.Where(c => Math.Abs(c.Hp - hp) <= tol && (mpHint is null || c.Mp == mpHint))
                          .OrderByDescending(c => c.Mp > 0)
                          .ThenBy(c => Math.Abs(c.Hp - hp))
                          .ToList();
            if (near.Count > 0) _char = near[0];
        }

        if (_char is not { } c) return false;

        _numMp.Value = Math.Min(_numMp.Maximum, c.Mp);
        _numMpSet.Value = Math.Min(_numMpSet.Maximum, c.Mp);
        _numHpSet.Value = Math.Min(_numHpSet.Maximum, c.Hp);

        // 计算最大 HP/MP 与属性：职业成长表 + param_plus + 装备
        await ComputeMaxStats();

        SetLocateInputVisible(false);
        return true;
    }

    /// <summary>
    /// 用存档中的角色等级/职业/param_plus 计算最大 HP/MP。
    /// 计算失败时置 null，界面退化为只显示当前值。
    /// </summary>
    /// <summary>
    /// 刷新最大 HP/MP 与角色属性。
    ///
    /// 数据优先级：
    ///   最大 HP/MP：游戏 UI 显示值 > 存档+职业表计算
    ///   属性：存档（等级/职业/param_plus/装备）合成计算
    ///
    /// 之所以 HP/MP 最大值优先读 UI：升级后上限会变，而存档不保存上限，
    /// 从职业表算需要 param_plus 准确，实测升级后 param_plus 变动较大容易偏差。
    /// </summary>
    private async Task ComputeMaxStats()
    {
        _maxHp = null;
        _maxMp = null;

        // 1) 尝试从游戏 UI 读取 HP/MP 最大值（菜单打开时最准）
        try
        {
            if (_mem is not null)
            {
                var ui = await ReadUiAsync();
                if (ui.HasHpMp)
                {
                    _maxHp = ui.MaxHp;
                    _maxMp = ui.MaxMp;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("存档等级推断", ex); }

        // 2) 确定当前加载的存档，并刷新属性面板
        //
        // 两个存档的背包匹配度可能都是 100%，无法区分。
        // 因此在 UI 读不到时，用「内存中角色对象的等级」来反推当前存档：
        // 哪个存档的等级能在内存里找到合理角色，就是它。
        try
        {
            var actor = await ResolveCurrentActor();
            if (actor.ActorId == 0)
            {
                _lblLevel.Text = _lblExp.Text = "--";
                if (_lblStats is not null) foreach (var label in _lblStats) label.Text = "--";
                return;
            }

            _maxHp ??= ActorStats.MaxHp(actor.ClassId, actor.Level, actor.ParamPlus[ActorStats.Mhp]);
            _maxMp ??= ActorStats.MaxMp(actor.ClassId, actor.Level, actor.ParamPlus[ActorStats.Mmp]);

            await RenderStats(actor, actor.ClassId, actor.Level, actor.ParamPlus);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("存档属性刷新", ex); }
    }

    /// <summary>
    /// 确定当前游戏加载存档中的主角。
    ///
    /// 判定顺序：
    ///   1. 若已有定位到的角色（_char），但其等级未知时，仍按背包匹配度选存档
    ///   2. 否则用内存中角色的等级反查：哪个存档的等级能在内存中找到合理角色
    /// </summary>
    private async Task<SaveReader.ActorStat> ResolveCurrentActor()
    {
        if (_mem is null) return default;

        if (_activeSavePath is string active && File.Exists(active))
        {
            var actor = await Task.Run(() => ReadMainActor(active));
            if (actor.ActorId != 0) return actor;
        }

        var saveLoc = new SaveBagLocator(_mem, FindSaveDir());
        var saves = saveLoc.SaveFiles();
        if (saves.Count == 0) return default;

        // 收集各存档的主角
        var candidates = new List<(string Path, SaveReader.ActorStat Actor)>();
        foreach (var sp in saves)
        {
            var a = await Task.Run(() => ReadMainActor(sp));
            if (a.ActorId != 0) candidates.Add((sp, a));
        }
        if (candidates.Count == 0) return default;

        // 单存档直接返回
        if (candidates.Count == 1)
        {
            _activeSavePath = candidates[0].Path;
            return candidates[0].Actor;
        }

        // 多存档：用内存角色对象的等级判定
        try
        {
            var auto = new AutoLocator(_mem);
            var levels = candidates.Select(c => c.Actor.Level).Distinct();
            var found = await Task.Run(() => auto.IdentifyActiveSave(levels));
            if (found is { } f)
            {
                var matches = candidates.Where(c => c.Actor.Level == f.Level).Take(2).ToArray();
                if (matches.Length == 1)
                {
                    _activeSavePath = matches[0].Path;
                    return matches[0].Actor;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("经验 Hash 读取", ex); }

        // 退化为按背包匹配度
        var identified = await IdentifySavesAsync();
        var best = UniqueBestSave(identified);
        if (best is not null)
        {
            var m = candidates.FirstOrDefault(c => c.Path == best.Path);
            if (m.Path is not null)
            {
                _activeSavePath = m.Path;
                return m.Actor;
            }
        }

        return default;
    }

    private static SaveIdentifier.Candidate? UniqueBestSave(List<SaveIdentifier.Candidate> candidates)
    {
        var best = candidates.FirstOrDefault();
        if (best is null || best.Score < 50) return null;
        return candidates.Skip(1).Any(other => other.Score == best.Score) ? null : best;
    }

    /// <summary>
    /// 渲染角色属性面板。
    ///
    /// 属性 = 职业成长表[等级] + @param_plus 加成。
    /// 注意：游戏内显示的数值还包含**装备加成**，本面板只反映基础值+成长加成。
    /// </summary>
    private async Task RenderStats(SaveReader.ActorStat actor, int classId, int level, int[] paramPlus)
    {
        _lblLevel.Text = $"Lv {level}（存档）";

        // ================== 经验两个数字的来源 ==================
        //
        // 【当前经验】内存 Hash（Game_Actor 的 @exp）
        //   实测会随游戏实时更新（打怪后 2411 → 2432）。
        //   结构：st_table_entry [hash][klass][seed][key=class_id][record=exp]
        //   用存档经验作参照选出正确条目（运行时只增不减）。
        //
        // 【还需经验】只存在于角色菜单 EXP 页的 UI 文本（type=304，y=120）。
        //   Hash 中没有这个值，游戏也未在内存保留计算结果。
        //   **不做任何公式推算** —— 读不到就如实显示"还需 --"，
        //   避免显示错误数字误导用户。
        int curExp = actor.Exp;

        try
        {
            if (_mem is not null)
            {
                var h = await Task.Run(() => new ExpHashReader(_mem).Read(classId, actor.Exp));
                if (h is int hv && hv > 0) curExp = hv;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("UI 读取经验", ex); }

        int needNext = 0;
        try
        {
            if (_mem is not null)
            {
                var ui = await ReadUiAsync();
                if (ui.ExpCur > 0) curExp = ui.ExpCur;   // EXP 页打开时以 UI 为准
                if (ui.ExpNext > 0) needNext = ui.ExpNext;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("游戏目录推断", ex); }

        _lblExp.Text = needNext > 0
            ? $"{curExp} / {(long)curExp + needNext}（还需 {needNext}）"
            : $"{curExp}（还需 --，打开角色菜单 EXP 页可读取）";

        // 六项属性
        if (_lblStats is null) return;
        int[] indices = { ActorStats.Atk, ActorStats.Def, ActorStats.Mat, ActorStats.Mdf, ActorStats.Agi, ActorStats.Luk };
        for (int i = 0; i < indices.Length && i < _lblStats.Length; i++)
        {
            // 职业基础 + param_plus（含升级与道具）+ 装备加成
            int? v = ActorStats.FullParam(classId, indices[i], level, paramPlus[indices[i]], actor.Equips);
            _lblStats[i].Text = v?.ToString() ?? "--";
        }
    }

    /// <summary>
    /// 显示/隐藏"定位输入"行。
    ///
    /// 定位成功后隐藏，界面只剩「游戏实时」+「锁定为」两组，
    /// 避免两个都叫"当前"的数值产生歧义。
    /// 点「重新定位」时再显示出来。
    /// </summary>
    private void SetLocateInputVisible(bool visible)
    {
        foreach (var c in new Control?[] { _numHp, _lblHpInput, _lblHpHint, _numMp, _lblMpInput })
        {
            if (c is not null) c.Visible = visible;
        }
        _btnLocate.Text = visible ? "定位角色" : "重新定位";
    }

    /// <summary>
    /// 点「定位角色」/「重新定位」。
    ///
    /// 「重新定位」优先走自动定位（用存档等级匹配），
    /// 因为升级后 Ruby GC 会搬移角色对象、HP 值也会变，
    /// 自动定位不依赖用户填写的旧数值。
    /// 自动定位失败才展开输入行让用户手动填。
    /// </summary>
    private async Task OnLocateButton()
    {
        if (_liveActors is not null) { RefreshLive(); return; }
        _chkLockHp.Checked = _chkLockMp.Checked = false;
        _activeSavePath = null;
        _party = null;
        if (_char is not null && _lblHpInput is { Visible: false })
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                if (await TryAutoLocate())
                {
                    var c = _char!.Value;
                    SetStatus($"已重新定位 HP=0x{c.HpAddr:X8}（{c.Hp}/{c.Mp}）", Color.SeaGreen);
                    return;
                }
            }
            finally { Cursor = Cursors.Default; }

            // 自动定位失败才让用户手动输入
            SetLocateInputVisible(true);
            SetStatus("自动定位失败，请填入游戏里当前的 HP 后点「定位角色」", Color.DarkOrange);
            return;
        }

        await LocateCharacter();
    }

    private async Task LocateCharacter()
    {
        if (_loc is null) { SetStatus("请先连接游戏", Color.DarkOrange); return; }

        int hp = (int)_numHp.Value;
        if (hp <= 0) { SetStatus("请填入游戏中的当前 HP", Color.DarkOrange); return; }

        Cursor = Cursors.WaitCursor;
        try
        {
            if (await TryLocateCharacter(hp))
            {
                var c = _char!.Value;
                SetStatus($"角色已定位 HP=0x{c.HpAddr:X} MP=0x{c.MpAddr:X}（{c.Hp}/{c.Mp}）", Color.SeaGreen);
            }
            else
            {
                _char = null;
                SetStatus($"未找到 HP={hp} 的角色，请核对数值", Color.Firebrick);
            }
        }
        finally { Cursor = Cursors.Default; }
    }

    private void RenameItem()
    {
        if (_lstItems.SelectedItems.Count == 0) { SetStatus("请选中一个物品", Color.DarkOrange); return; }
        var selected = _lstItems.SelectedItems[0];
        int id = selected.Tag switch
        {
            BagLocatorV2.Entry entry => entry.ItemId,
            LivePartyEditor.ItemKey { Kind: LivePartyEditor.Kind.Item } key => key.Id,
            _ => 0
        };
        if (id <= 0) return;
        string cur = selected.SubItems[1].Text;
        using var dlg = new Form
        {
            Text = $"命名物品 #{id}",
            ClientSize = new Size(320, 110),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            Font = Font
        };
        var tb = new TextBox { Text = cur, Location = new Point(16, 18), Width = 288 };
        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Location = new Point(150, 60), Width = 70 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(230, 60), Width = 70 };
        dlg.Controls.AddRange(new Control[] { tb, ok, cancel });
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;

        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var name = tb.Text.Trim();
        if (name.Length == 0) return;

        _names?.SetName(id, name);
        RenderCatalog();
        selected.SubItems[1].Text = name;
        SetStatus($"物品 #{id} 已命名为「{name}」（已保存）", Color.SeaGreen);
    }

    private async Task ScanAllPages()
    {
        if (_mem is null) { SetStatus("请先连接游戏", Color.DarkOrange); return; }

        Cursor = Cursors.WaitCursor;
        List<(long Page, List<BagLocatorV2.Entry> Items)> pages;
        try
        {
            var bag = new BagLocatorV2(_mem);
            var all = await Task.Run(bag.ScanAll);
            pages = all.GroupBy(e => e.EntryBase & ~0xFFFL)
                        .Select(g => (Page: g.Key, Items: g.GroupBy(e => e.ItemId).Select(x => x.Last()).OrderBy(e => e.ItemId).ToList()))
                        .Where(x => x.Items.Count >= 2)
                        .OrderByDescending(x => x.Items.Count)
                        .Take(120)
                        .ToList();
        }
        finally { Cursor = Cursors.Default; }

        if (pages.Count == 0) { SetStatus("未找到任何候选页", Color.Firebrick); return; }

        using var dlg = new Form
        {
            Text = "选择背包所在页（对照游戏里的物品与数量）",
            ClientSize = new Size(640, 470),
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            Font = Font
        };

        var lv = new ListView
        {
            Location = new Point(12, 12),
            Size = new Size(616, 390),
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false
        };
        lv.Columns.Add("页地址", 110);
        lv.Columns.Add("种类", 56);
        lv.Columns.Add("内容预览（ID:数量）", 430);

        foreach (var (page, items) in pages)
        {
            var it = new ListViewItem($"0x{page:X8}");
            it.SubItems.Add(items.Count.ToString());
            it.SubItems.Add(string.Join("  ", items.Take(14).Select(e => $"{e.ItemId}:{e.Qty}")));
            it.Tag = page;
            lv.Items.Add(it);
        }
        dlg.Controls.Add(lv);

        var ok = new Button { Text = "用这个页", DialogResult = DialogResult.OK, Location = new Point(430, 415), Width = 100 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(545, 415), Width = 70 };
        dlg.Controls.Add(ok);
        dlg.Controls.Add(cancel);
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;

        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (lv.SelectedItems.Count == 0) { SetStatus("未选择页", Color.DarkOrange); return; }

        if (lv.SelectedItems[0].Tag is not long chosen) { SetStatus("选择无效", Color.Firebrick); return; }
        var chosenItems = pages.First(p => p.Page == chosen).Items;
        _bagItems = chosenItems;

        _lstItems.BeginUpdate();
        _lstItems.Items.Clear();
        foreach (var e in _bagItems) AddItemRow(e);
        _lstItems.EndUpdate();

        _lblItemInfo.Text = $"共 {_bagItems.Count} 种物品（手动指定页 0x{chosen:X8}）";
        SetStatus($"已锁定背包页 0x{chosen:X8}", Color.SeaGreen);
    }

    private void AddItemRow(BagLocatorV2.Entry e)
    {
        var it = new ListViewItem(e.ItemId.ToString());
        it.SubItems.Add(_names?.NameOf(e.ItemId) ?? $"物品#{e.ItemId}");
        it.SubItems.Add(e.Qty.ToString());
        it.SubItems.Add($"0x{e.EntryBase:X}");
        it.Tag = e;
        _lstItems.Items.Add(it);
    }

    private async Task RefreshBag()
    {
        if (_liveActors is not null) { RefreshLive(); return; }
        if (_loc is null || _mem is null) return;

        Cursor = Cursors.WaitCursor;
        try
        {
            // 存档驱动的精确定位：
            //   1. 从存档读取权威物品清单（ID → 数量）
            //   2. 在内存中按 (ID, 数量) 精确匹配
            //   3. 存档不可用时退回"内部引用闭环"启发式
            //
            // 为什么必须用存档：实测真实背包条目散落在 0x0DC00000~0x0DC80000
            // 约 512KB 范围（ID 3 在 0x0DC41000，ID 4 在 0x0DC5818C），
            // 分簇启发式只能找到其中 11 项。
            var saveLoc = new SaveBagLocator(_mem, FindSaveDir());
            var result = await Task.Run(saveLoc.Locate);
            _identifiedSaves = saveLoc.Candidates;
            _activeSavePath = UniqueBestSave(_identifiedSaves)?.Path;

            _bagItems = result.Entries;

            _lstItems.BeginUpdate();
            _lstItems.Items.Clear();
            foreach (var e in _bagItems) AddItemRow(e);
            _lstItems.EndUpdate();

            _lblItemInfo.Text = _bagItems.Count > 0
                ? $"共 {_bagItems.Count} 种物品 · 来源：{result.Source} · 金钱 {result.Gold:N0}"
                : "未找到背包（请确认已进入存档）";
        }
        finally { Cursor = Cursors.Default; }
    }

    /// <summary>
    /// 定位游戏根目录（存档 Save*.rvdata2 直接放在这里）。
    /// 优先从游戏进程推断，其次从修改器自身位置推断。
    /// </summary>
    private string FindSaveDir()
    {
        if (_saveDirectoryOverride is not null) return _saveDirectoryOverride;
        if (_mem?.GameDirectory is string gameDirectory) return gameDirectory;

        // 2. 从修改器自身位置推断（dist 的上一级通常是游戏目录）
        var exeDir = AppContext.BaseDirectory;
        foreach (var c in new[] { Path.Combine(exeDir, "..", ".."), Path.Combine(exeDir, ".."), exeDir })
        {
            try
            {
                var full = Path.GetFullPath(c);
                if (HasSave(full)) return full;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("Game_Party 定位", ex); }
        }

        return exeDir;
    }

    private static bool HasSave(string dir)
    {
        try { return Directory.Exists(dir) && (Directory.GetFiles(dir, "Save*.rvdata2").Length > 0 || (Directory.Exists(Path.Combine(dir, "Save")) && Directory.GetFiles(Path.Combine(dir, "Save"), "Save*.rvdata2").Length > 0)); }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private void ApplyItem()
    {
        if (_liveParty is not null) { WriteLiveItem(); return; }
        if (_mem is { CanWrite: false }) return;
        if (_loc is null || _mem is null) { SetStatus("请先连接", Color.DarkOrange); return; }
        if (_lstItems.SelectedItems.Count == 0) { SetStatus("请选中一个物品", Color.DarkOrange); return; }
        if (_lstItems.SelectedItems[0].Tag is not BagLocatorV2.Entry e) return;

        int target = (int)_numItemSet.Value;
        var writer = new BagLocatorV2(_mem);
        if (writer.WriteQty(e, target))
        {
            _lstItems.SelectedItems[0].SubItems[2].Text = target.ToString();
            SetStatus($"{_names?.NameOf(e.ItemId)} → {target}  (0x{e.QtyAddr:X8})", Color.SeaGreen);
        }
        else SetStatus("写入失败：物品地址已失效或不可写，请刷新背包", Color.Firebrick);
    }

    /// <summary>
    /// 定位 Game_Party 并读取当前灵魂（金钱）数量。
    /// 用「物品清单匹配度」识别出的当前存档取其 @gold，
    /// 不能按修改时间挑存档——玩家可能正加载旧存档。
    /// </summary>
    private async Task<PartyLocator.Party?> LocateSoul()
    {
        if (_mem is null) return null;
        var partyLoc = new PartyLocator(_mem);

        try
        {
            var saveLoc = new SaveBagLocator(_mem, FindSaveDir());
            var identified = await IdentifySavesAsync();
            foreach (var c in identified.Where(x => x.Gold >= 0))
            {
                var found = await Task.Run(() => partyLoc.FindByGoldOnly(c.Gold));
                if (found is { } fp)
                {
                    _party = fp;
                    return fp;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("灵魂刷新", ex); }

        // 退回：用界面输入值
        int cur = (int)_numSoulCur.Value;
        if (cur >= 0)
        {
            var p = await Task.Run(() => partyLoc.Find(cur, saveSteps: -1));
            if (p is { } pp) { _party = pp; return pp; }
        }
        return null;
    }

    /// <summary>刷新灵魂显示（只读，不写入）。</summary>
    private async Task RefreshSoul()
    {
        if (_mem is null) return;

        var p = _party ?? await LocateSoul();
        if (p is not { } pp)
        {
            _lblSoulNow.Text = "未定位";
            return;
        }

        var partyLoc = new PartyLocator(_mem);
        int? now = partyLoc.ReadGold(pp);
        if (now is null) { _party = null; _lblSoulNow.Text = "地址失效，请重新定位"; return; }
        _lblSoulNow.Text = $"当前 {now}";
        if (now is int n && n >= 0)
            _numSoulCur.Value = Math.Min(_numSoulCur.Maximum, n);
    }

    private async Task DoSoul()
    {
        if (_liveParty is not null) { WriteLiveSouls(); return; }
        if (_mem is { CanWrite: false }) return;
        if (_loc is null || _mem is null) { SetStatus("请先连接", Color.DarkOrange); return; }

        var partyLoc = new PartyLocator(_mem);

        // 优先：用"物品清单匹配度"识别出的当前存档，取其 @gold 定位 Game_Party。
        // 不能按修改时间挑存档——玩家可能正加载旧存档。
        PartyLocator.Party? party = _party is { } cached && partyLoc.ReadGold(cached) is not null ? cached : null;
        int enteredSoul = (int)_numSoulCur.Value;
        if (party is null)
            party = await Task.Run(() => partyLoc.Find(enteredSoul, saveSteps: -1));
        if (party is null)
        try
        {
            var saveLoc = new SaveBagLocator(_mem, FindSaveDir());
            var identified = await IdentifySavesAsync();
            foreach (var c in identified.Where(x => x.Gold >= 0))
            {
                var found = await Task.Run(() => partyLoc.FindByGoldOnly(c.Gold));
                if (found is { } fp) { party = fp; break; }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { ErrorLog.Write("其他容错", ex); }

        if (party is not { } p)
        {
            _lblSoulNow.Text = "未定位";
            SetStatus("未找到 Game_Party 对象，请核对灵魂值", Color.Firebrick);
            return;
        }

        _party = p;
        int? now = partyLoc.ReadGold(p);
        _lblSoulNow.Text = $"已定位 {now}" + (p.Steps > 0 ? $"（步数 {p.Steps}）" : "");
        if (now is int n && n >= 0)
            _numSoulCur.Value = Math.Min(_numSoulCur.Maximum, n);

        int target = (int)_numSoulSet.Value;
        if (partyLoc.WriteGold(p, target))
            SetStatus($"灵魂 {now} → {target}  (0x{p.GoldAddr:X8})", Color.SeaGreen);
        else SetStatus("灵魂写入失败", Color.Firebrick);
    }

    private void OnTick()
    {
        PollInventoryGame();
        if (_loc is null || _mem is null || !_mem.IsOpen) return;

        if (_operationCancellation?.IsCancellationRequested == true) return;
        if (!_mem.IsAlive)
        {
            _operationCancellation?.Cancel();
            ResetLocatedState();
            _ticker.Stop();
            if (!_busy) ReleaseConnection();
            SetStatus("游戏已退出，请重新连接", Color.Firebrick);
            return;
        }
        if (_liveActors is not null) { TickLive(); return; }
        if (!_busy && Environment.TickCount64 >= _nextStatsRefresh)
        {
            _nextStatsRefresh = Environment.TickCount64 + 10_000;
            _ = RunOperationAsync(async () =>
            {
                await ComputeMaxStats();
                if (_party is not null) await RefreshSoul();
            }, background: true);
        }

        // 断线检测：游戏退出后句柄仍非零，读写会静默失败，界面会停在旧值。
        // 连续 3 次读失败即判定为已断开，停表并提示。
        if (_char is { } c0)
        {
            if (!ValidateCharacter(c0))
            {
                if (++_readFailStreak >= 3)
                {
                    _ticker.Stop();
                    _operationCancellation?.Cancel();
                    ResetLocatedState();
                    _lblHpNow.Text = "--";
                    _lblMpNow.Text = "--";
                    SetStatus("游戏已退出或地址失效，请重新连接", Color.Firebrick);
                    return;
                }
            }
            else _readFailStreak = 0;
            if (_readFailStreak > 0) return;
        }

        if (_char is { } c)
        {
            if (_mem.ReadRawInt32(c.HpAddr) is int hpRaw && (hpRaw & 1) == 1)
            {
                int hp = hpRaw >> 1;
                _lblHpNow.Text = _maxHp is int mh ? $"{hp} / {mh}" : hp.ToString();
                if (_mem.CanWrite && _chkLockHp.Checked)
                {
                    int want = (int)_numHpSet.Value;
                    if (hp != want) _mem.WriteRawInt32(c.HpAddr, GameMemory.EncodeFixnum(want));
                }
                else if (_numHpSet.Value == _numHpSet.Minimum && hp > 0)
                {
                    // 未锁定且锁定值还是初始 0 时，自动跟随实时血量，
                    // 避免用户勾选"锁定"时锁成 0（即死）
                    _numHpSet.Value = Math.Min(_numHpSet.Maximum, hp);
                }
            }

            if (_mem.ReadRawInt32(c.MpAddr) is int mpRaw && (mpRaw & 1) == 1)
            {
                int mp = mpRaw >> 1;
                _lblMpNow.Text = _maxMp is int mm ? $"{mp} / {mm}" : mp.ToString();
                if (_mem.CanWrite && _chkLockMp.Checked)
                {
                    int want = (int)_numMpSet.Value;
                    if (mp != want) _mem.WriteRawInt32(c.MpAddr, GameMemory.EncodeFixnum(want));
                }
            }
        }
    }

    /// <summary>连续读失败计数，用于断线判定。</summary>
    private int _readFailStreak;

    // 缓存的 Game_Party 位置（切换存档后会失效，需重新定位）
    private PartyLocator.Party? _party;


    // 缓存的 Game_Party 位置（切换存档后会失效，需重新定位）
    // 角色最大 HP/MP（由职业成长表 + param_plus 计算，定位后填充）
    private int? _maxHp;
    private int? _maxMp;
    private async Task RunOperationAsync(Func<Task> operation, bool background = false)
    {
        if (_busy || _closePending) return;
        _busy = true;
        _uiSnapshot = null;
        _identifiedSaves = null;
        _operationCancellation = new CancellationTokenSource();
        if (_mem is not null) _mem.Cancellation = _operationCancellation.Token;
        SetOperationControls(false);
        if (!background) SetStatus("正在扫描，可点击取消", Color.SteelBlue);
        try
        {
            await operation();
            _operationCancellation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            ResetLocatedState();
            SetStatus("扫描已取消，可重新连接或定位", Color.DarkOrange);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("后台操作", ex);
            ResetLocatedState();
            SetStatus($"操作失败：{ex.Message}", Color.Firebrick);
        }
        finally
        {
            if (_mem is not null) _mem.Cancellation = default;
            _operationCancellation.Dispose();
            _operationCancellation = null;
            _busy = false;
            if (_mem is { IsAlive: false }) ReleaseConnection();
            Cursor = Cursors.Default;
            _nextStatsRefresh = Environment.TickCount64 + 10_000;
            SetOperationControls(true);
            if (_closePending) Close();
        }
    }

    private void ReleaseConnection()
    {
        _mem?.Dispose();
        _mem = null;
        _loc = null;
        _liveActors = null;
        _liveParty = null;
        SetOperationControls(true);
    }

    private void SetOperationControls(bool enabled)
    {
        foreach (var control in new Control[] { _btnAttach, _btnLocate, _btnSoul,
            _btnItemApply, _btnItemRefresh, _btnScan, _btnSaveDir, _btnRename })
            control.Enabled = enabled;
        _btnCancel.Enabled = !enabled;
        bool canWrite = _mem?.CanWrite == true;
        _chkLockHp.Enabled = _chkLockMp.Enabled = _numHpSet.Enabled = _numMpSet.Enabled = enabled && canWrite;
        _btnSoul.Enabled = _btnItemApply.Enabled = _numItemSet.Enabled = enabled && canWrite;
        UpdateLiveControls();
        UpdatePortedControls();
    }

    private void ResetLocatedState()
    {
        _char = null;
        _party = null;
        _liveActor = null;
        _liveItems.Clear();
        _maxHp = _maxMp = null;
        _activeSavePath = null;
        _identifiedSaves = null;
        _uiSnapshot = null;
        _bagItems.Clear();
        _lstItems.Items.Clear();
        _chkLockHp.Checked = _chkLockMp.Checked = false;
        _readFailStreak = 0;
        _lblHpNow.Text = _lblMpNow.Text = _lblLevel.Text = _lblExp.Text = "--";
        _lblSoulNow.Text = "未定位";
        _lblItemInfo.Text = "";
        if (_lblStats is not null) foreach (var label in _lblStats) label.Text = "--";
        ResetPortedState();
        SetLocateInputVisible(true);
    }

    private bool ValidateCharacter(AddressLocator.CharacterAddrs character)
    {
        if (_mem is null || character.MpAddr != character.HpAddr - 4 ||
            !_mem.TryRead(character.MpAddr, 16, out var data)) return false;
        int mp = BitConverter.ToInt32(data, 0), hp = BitConverter.ToInt32(data, 4);
        uint pointer = BitConverter.ToUInt32(data, 12);
        return (mp & 1) == 1 && (hp & 1) == 1 && (mp >> 1) is >= 0 and <= 9_999_999
            && (hp >> 1) is >= 0 and <= 9_999_999 && BitConverter.ToInt32(data, 8) == 0
            && pointer >= 0x03000000 && pointer < 0x20000000 && (pointer & 3) == 0;
    }

    private async Task<UiValueReader.HpMpDisplay> ReadUiAsync()
    {
        if (_uiSnapshot is { } snapshot) return snapshot;
        if (_mem is null) return default;
        var memory = _mem;
        var result = await Task.Run(() => new UiValueReader(memory).Read());
        _uiSnapshot = result;
        return result;
    }

    private async Task<List<SaveIdentifier.Candidate>> IdentifySavesAsync()
    {
        if (_identifiedSaves is not null) return _identifiedSaves;
        if (_mem is null) return new();
        var memory = _mem;
        var paths = new SaveBagLocator(memory, FindSaveDir()).SaveFiles();
        _identifiedSaves = await Task.Run(() => SaveIdentifier.Identify(memory, paths));
        return _identifiedSaves;
    }

    private static SaveReader.ActorStat ReadMainActor(string path)
    {
        var (_, _, _, menuActorId) = SaveReader.ReadParty(path);
        var actors = SaveReader.ReadActorStats(path);
        var actor = actors.FirstOrDefault(value => value.ActorId == menuActorId);
        return actor.ActorId == 0 ? actors.FirstOrDefault() : actor;
    }

}
