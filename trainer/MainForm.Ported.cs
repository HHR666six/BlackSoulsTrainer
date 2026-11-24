using Microsoft.Win32;

namespace BlackSoulsTrainer;

public sealed partial class MainForm
{
    private static readonly string[] ParameterNames = ["攻击力", "防御力", "魔力", "魔法防御", "速度", "运"];
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Label[] _parameterValues = ParameterNames.Select(_ => PortedLabel("--")).ToArray();
    private readonly Label[] _rateValues = ActorStats.CombatRates.Select(_ => PortedLabel("--")).ToArray();
    private readonly NumericUpDown[] _parameterTargets = ParameterNames.Select(_ => PortedNumber(int.MinValue, int.MaxValue)).ToArray();
    private readonly Button[] _writeParameters = ParameterNames.Select(_ => PortedButton("修改")).ToArray();
    private readonly Label _parameterStatus = PortedLabel("");
    private readonly Label _karmaValue = PortedLabel("--");
    private readonly Label _karmaStatus = PortedLabel("");
    private readonly NumericUpDown _karmaTarget = PortedNumber(0, GameMemory.MaxFixnum);
    private readonly Button _writeKarma = PortedButton("修改");
    private readonly Label _catalogStatus = PortedLabel("未启动道具编辑模式");
    private readonly Button _startCatalogGame = PortedButton("启动游戏");
    private readonly Button _addCatalogItem = PortedButton("添加到背包");
    private readonly NumericUpDown _catalogQuantity = PortedNumber(1, LivePartyEditor.MaxQuantity);
    private readonly ComboBox _catalogCategory = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 118 };
    private readonly TextBox _catalogSearch = new() { PlaceholderText = "搜索名称或 ID", Width = 175 };
    private readonly ListView _catalogList = new()
    {
        View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Fill
    };
    private List<LivePartyEditor.CatalogItem>? _catalog;
    private InventoryGame? _inventoryGame;
    private string? _inventorySource;
    private bool _startingCatalogGame, _waitingKarma;
    private TabPage? _catalogTab;

    private static Label PortedLabel(string text) =>
        new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };

    private static Button PortedButton(string text) =>
        new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };

    private static NumericUpDown PortedNumber(int min, int max) =>
        new() { Minimum = min, Maximum = max, Width = 125, ThousandsSeparator = true, Anchor = AnchorStyles.Left };

    private TabPage BuildAttributesTab()
    {
        var page = new TabPage("属性与业力") { AutoScroll = true };
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(16) };
        var parameters = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
        for (int i = 0; i < 4; i++) parameters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < ParameterNames.Length; i++)
        {
            parameters.Controls.Add(PortedLabel(ParameterNames[i]), 0, i);
            parameters.Controls.Add(_parameterValues[i], 1, i);
            parameters.Controls.Add(_parameterTargets[i], 2, i);
            parameters.Controls.Add(_writeParameters[i], 3, i);
        }
        int karmaRow = ParameterNames.Length;
        parameters.Controls.Add(PortedLabel("业力"), 0, karmaRow);
        parameters.Controls.Add(_karmaValue, 1, karmaRow);
        parameters.Controls.Add(_karmaTarget, 2, karmaRow);
        parameters.Controls.Add(_writeKarma, 3, karmaRow);
        layout.Controls.Add(SectionLabel("角色属性"));
        layout.Controls.Add(parameters);
        layout.Controls.Add(_parameterStatus);
        layout.Controls.Add(_karmaStatus);
        layout.Controls.Add(SectionLabel("战斗倍率"));
        var rates = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        for (int i = 0; i < ActorStats.CombatRates.Length; i++)
        {
            rates.Controls.Add(PortedLabel(ActorStats.CombatRates[i].Name), 0, i);
            rates.Controls.Add(_rateValues[i], 1, i);
        }
        layout.Controls.Add(rates);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildCatalogTab()
    {
        _catalogTab = new TabPage("道具目录");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(16) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var filters = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        _catalogCategory.Items.Add("全部类别");
        foreach (var category in Enum.GetValues<LivePartyEditor.Category>())
            _catalogCategory.Items.Add(LivePartyEditor.CategoryName(category));
        _catalogCategory.SelectedIndex = 0;
        filters.Controls.AddRange([_catalogCategory, _catalogSearch, _startCatalogGame]);
        _catalogList.Columns.Add("ID", 56);
        _catalogList.Columns.Add("名称", 235);
        _catalogList.Columns.Add("类别", 100);
        _catalogList.Columns.Add("背包数量", 80);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        actions.Controls.AddRange([_catalogQuantity, _addCatalogItem]);
        layout.Controls.Add(filters, 0, 0);
        layout.Controls.Add(_catalogList, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        layout.Controls.Add(_catalogStatus, 0, 3);
        _catalogTab.Controls.Add(layout);
        return _catalogTab;
    }

    private void WirePortedControls()
    {
        for (int i = 0; i < _writeParameters.Length; i++)
        {
            int index = i;
            _writeParameters[i].Click += (_, _) => WriteParameter(index);
        }
        _writeKarma.Click += (_, _) => WriteKarma();
        _startCatalogGame.Click += async (_, _) => await StartCatalogGame();
        _addCatalogItem.Click += (_, _) => AddCatalogItem();
        _catalogSearch.TextChanged += (_, _) => RenderCatalog();
        _catalogCategory.SelectedIndexChanged += (_, _) => RenderCatalog();
        _catalogList.SelectedIndexChanged += (_, _) => UpdatePortedControls();
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            if (_tabs.SelectedTab == _catalogTab && !_busy && _liveActor is not null) RefreshLive();
        };
    }

    private void RefreshPortedState(LiveActorReader.Snapshot actor)
    {
        for (int i = 0; i < _parameterValues.Length; i++)
            _parameterValues[i].Text = actor.Parameters?[i + ActorStats.Atk].ToString("N0") ?? "--";
        for (int i = 0; i < _rateValues.Length; i++)
            _rateValues[i].Text = actor.CombatRates?[i].ToString("0.##%") ?? "--";
        _karmaValue.Text = _liveParty?.ReadKarma()?.ToString("N0") ?? "--";
        if (_tabs.SelectedTab != _catalogTab) return;
        if (_catalog is null && _liveParty?.ReadCatalog(actor.Owner) is { } catalog)
        {
            _catalog = catalog;
            RenderCatalog();
        }
        UpdateCatalogCounts();
    }

    private void ResetPortedState()
    {
        foreach (var label in _parameterValues) label.Text = "--";
        foreach (var label in _rateValues) label.Text = "--";
        _karmaValue.Text = "--";
        _parameterStatus.Text = "";
        if (!_waitingKarma) _karmaStatus.Text = "";
        _catalog = null;
        _catalogList.Items.Clear();
        UpdatePortedControls();
    }

    private LivePartyEditor.CatalogItem? SelectedCatalogItem =>
        _catalogList.SelectedItems.Count == 1 ? _catalogList.SelectedItems[0].Tag as LivePartyEditor.CatalogItem : null;

    private void RenderCatalog()
    {
        var selected = SelectedCatalogItem?.Key;
        string query = _catalogSearch.Text.Trim();
        int filter = _catalogCategory.SelectedIndex - 1;
        _catalogList.BeginUpdate();
        try
        {
            _catalogList.Items.Clear();
            foreach (var item in _catalog ?? [])
            {
                if (filter >= 0 && (int)item.Category != filter) continue;
                string name = item.Key.Kind == LivePartyEditor.Kind.Item
                    ? _names?.NameOf(item.Key.Id, item.Name) ?? item.Name : item.Name;
                string id = item.Key.Id.ToString();
                if (query.Length > 0 && !name.Contains(query, StringComparison.OrdinalIgnoreCase) && id != query) continue;
                var row = new ListViewItem([id, name, LivePartyEditor.CategoryName(item.Category), "0"]) { Tag = item };
                _catalogList.Items.Add(row);
                row.Selected = item.Key == selected;
            }
            UpdateCatalogCounts();
        }
        finally { _catalogList.EndUpdate(); }
        UpdatePortedControls();
    }

    private void UpdateCatalogCounts()
    {
        if (_catalogList.Items.Count == 0) return;
        var counts = _liveItems.ToDictionary(item => item.Key, item => item.Quantity);
        foreach (ListViewItem row in _catalogList.Items)
        {
            var item = (LivePartyEditor.CatalogItem)row.Tag!;
            string amount = counts.GetValueOrDefault(item.Key).ToString();
            if (row.SubItems[3].Text != amount) row.SubItems[3].Text = amount;
        }
    }

    private void UpdatePortedControls()
    {
        bool writable = !_busy && !_startingCatalogGame && _mem?.CanWrite == true && _liveActor is not null;
        bool hasParameters = writable && _liveActor?.Parameters is not null;
        for (int i = 0; i < _writeParameters.Length; i++)
            _writeParameters[i].Enabled = _parameterTargets[i].Enabled = hasParameters;
        bool staged = _inventoryGame is { IsRunning: true, Pending: false };
        _writeKarma.Enabled = _karmaTarget.Enabled = writable && !_waitingKarma &&
            (staged || _liveParty?.CanWriteKarma() == true);
        _startCatalogGame.Enabled = !_busy && !_startingCatalogGame && _inventoryGame is not { IsRunning: true };
        _btnAttach.Enabled = !_busy && !_startingCatalogGame;
        var item = SelectedCatalogItem;
        int remaining = item is null ? 0 : item.Limit - (_liveItems.Find(stack => stack.Key == item.Key)?.Quantity ?? 0);
        _catalogQuantity.Maximum = Math.Max(1, remaining);
        _addCatalogItem.Enabled = _catalogQuantity.Enabled = writable && staged && remaining > 0;
    }

    private void WriteParameter(int index)
    {
        if (!_writeParameters[index].Enabled || _liveActor is not { } actor) return;
        int target = (int)_parameterTargets[index].Value;
        int? result = _liveActors?.WriteParameter(actor.Owner, index + ActorStats.Atk, target);
        RefreshLive();
        _parameterStatus.Text = result switch
        {
            null => "写入失败，角色或属性已变化",
            int actual when actual != target => $"已调整至最接近的可用值：{actual:N0}",
            int actual => $"已修改为 {actual:N0}"
        };
    }

    private void WriteKarma()
    {
        if (!_writeKarma.Enabled || _liveActor is not { } actor) return;
        int target = (int)_karmaTarget.Value;
        if (_inventoryGame is { IsRunning: true, Pending: false } game)
        {
            _waitingKarma = QueueInventoryRequest(() => game.SetKarma(actor.Owner, target), _karmaStatus);
            UpdatePortedControls();
            return;
        }
        bool written = _liveParty?.WriteKarma(actor.Owner, target) == true;
        RefreshLive();
        _karmaStatus.Text = written ? "业力已修改" : "写入失败，请确认当前角色与地图";
    }

    private void AddCatalogItem()
    {
        if (!_addCatalogItem.Enabled || _liveActor is not { } actor ||
            SelectedCatalogItem is not { } item || _inventoryGame is not { } game) return;
        QueueInventoryRequest(() => game.Add(actor.Owner, item, (int)_catalogQuantity.Value), _catalogStatus);
        UpdatePortedControls();
    }

    private static bool QueueInventoryRequest(Action request, Label status)
    {
        try
        {
            request();
            status.Text = "等待游戏处理请求";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorLog.Write("提交游戏请求", ex);
            status.Text = $"提交失败：{ex.Message}";
            return false;
        }
    }

    private async Task StartCatalogGame()
    {
        if (!_startCatalogGame.Enabled) return;
        string? steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        string initial = _inventorySource ?? _mem?.GameDirectory ??
            (steam is null ? "" : Path.Combine(steam, "steamapps", "common", "BLACK SOULS"));
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择 BLACK SOULS 游戏目录", UseDescriptionForTitle = true, SelectedPath = initial
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string selectedPath = dialog.SelectedPath;
        _startingCatalogGame = true;
        UpdatePortedControls();
        _catalogStatus.Text = "正在准备并启动游戏";
        try
        {
            var game = await Task.Run(() => InventoryGame.Start(selectedPath));
            _inventoryGame = game;
            if (IsDisposed) return;
            _inventorySource = selectedPath;
            ReleaseConnection();
            _ticker.Start();
            for (int attempt = 0; attempt < 25 && game.IsRunning && _mem is null; attempt++)
            {
                await Task.Delay(200);
                if (IsDisposed || !game.IsRunning) return;
                await RunOperationAsync(Attach, background: true);
            }
            if (IsDisposed) return;
            _catalogStatus.Text = !game.IsRunning ? "游戏已退出" :
                _mem is not null ? "道具编辑模式已启动" : "已启动游戏，请手动连接";
            _ticker.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ErrorLog.Write("启动道具编辑模式", ex);
            if (!IsDisposed) _catalogStatus.Text = $"启动失败：{ex.Message}";
        }
        finally
        {
            _startingCatalogGame = false;
            if (!IsDisposed) UpdatePortedControls();
        }
    }

    private void PollInventoryGame()
    {
        if (_busy || _inventoryGame is not { } game) return;
        if (!game.IsRunning)
        {
            if (_waitingKarma) _karmaStatus.Text = "游戏已退出";
            _waitingKarma = false;
            _catalogStatus.Text = "道具编辑模式已退出";
            _inventoryGame = null;
            UpdatePortedControls();
            return;
        }
        Label status = _waitingKarma ? _karmaStatus : _catalogStatus;
        if (game.ResumeGameForPendingAdd(Handle) is string activation) status.Text = activation;
        if (game.Poll() is not string result) return;
        _waitingKarma = false;
        RefreshLive();
        status.Text = result;
        UpdatePortedControls();
    }
}
