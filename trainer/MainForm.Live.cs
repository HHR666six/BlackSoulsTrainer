namespace BlackSoulsTrainer;

public sealed partial class MainForm
{
    private LiveActorReader? _liveActors;
    private LivePartyEditor? _liveParty;
    private LiveActorReader.Snapshot? _liveActor;
    private List<LivePartyEditor.ItemStack> _liveItems = [];
    private long _nextLiveRefresh;

    private void RefreshLive()
    {
        _nextLiveRefresh = Environment.TickCount64 + 750;
        if (_liveActors is null || _liveParty is null || _mem is null) return;

        string connected = _mem.CanWrite ? "已连接" : "已连接（只读）";
        if (_liveActors.Read() is not { } actor)
        {
            ResetLocatedState();
            SetStatus($"{connected} · 等待开始新游戏或载入存档", Color.SteelBlue);
            UpdateLiveControls();
            return;
        }

        int? souls = _liveParty.ReadSouls(actor.Owner);
        var items = _liveParty.ReadInventory(actor.Owner);
        if (!_liveActors.IsCurrent(actor.Owner, actor.Health))
        {
            ResetLocatedState();
            SetStatus($"{connected} · 等待重新定位角色", Color.SteelBlue);
            UpdateLiveControls();
            return;
        }

        if (_liveActor?.Owner != actor.Owner || _liveActor.Health.HpAddress != actor.Health.HpAddress ||
            _liveActor.Health.MpAddress != actor.Health.MpAddress)
        {
            ResetLocatedState();
            _numHpSet.Value = Math.Min(_numHpSet.Maximum, actor.Health.Hp);
            _numMpSet.Value = Math.Min(_numMpSet.Maximum, actor.Health.Mp);
            if (actor.Parameters is { } parameters)
                for (int i = 0; i < _parameterTargets.Length; i++)
                    _parameterTargets[i].Value = parameters[i + ActorStats.Atk];
            if (_liveParty.ReadKarma() is int karma)
                _karmaTarget.Value = Math.Clamp(karma, 0, GameMemory.MaxFixnum);
        }

        _liveActor = actor;
        SetLocateInputVisible(false);
        string role = string.IsNullOrWhiteSpace(actor.Name) ? $"角色 #{actor.Owner.ActorId}" : actor.Name;
        string slot = actor.SaveSlot is int index ? $"存档 {index:D2}" : "当前游戏";
        SetStatus($"{connected} · {slot} · {role}", Color.SeaGreen);
        _lblHpNow.Text = FormatVital(actor.Health.Hp, actor.Parameters?[ActorStats.Mhp]);
        _lblMpNow.Text = FormatVital(actor.Health.Mp, actor.Parameters?[ActorStats.Mmp]);
        _lblLevel.Text = $"Lv {actor.Level}";
        _lblExp.Text = FormatLiveExperience(actor);
        if (_lblStats is not null)
        {
            for (int i = 0; i < _lblStats.Length; i++)
                _lblStats[i].Text = actor.Parameters?[i + ActorStats.Atk].ToString("N0") ?? "--";
        }
        _lblSoulNow.Text = souls is int amount ? $"当前 {amount:N0}" : "未定位";
        if (souls is >= 0 and int count) _numSoulCur.Value = Math.Min(_numSoulCur.Maximum, count);
        RenderLiveItems(items);
        RefreshPortedState(actor);
        UpdateLiveControls();
        UpdatePortedControls();
    }

    private void TickLive()
    {
        if (_liveActors is null || _busy) return;
        if (Environment.TickCount64 >= _nextLiveRefresh) RefreshLive();
        if (_liveActor is not { } actor || (!_chkLockHp.Checked && !_chkLockMp.Checked)) return;

        if (!_liveActors.IsCurrent(actor.Owner, actor.Health))
        {
            RefreshLive();
            return;
        }
        if (_chkLockHp.Checked) _liveActors.WriteVital(actor, hp: true, (int)_numHpSet.Value);
        if (_chkLockMp.Checked) _liveActors.WriteVital(actor, hp: false, (int)_numMpSet.Value);
    }

    private void UpdateLiveControls()
    {
        if (_liveActors is null) return;
        bool canWrite = _mem?.CanWrite == true && _liveActor is not null && !_busy;
        bool canLock = canWrite && _liveActor?.Parameters is not null;
        if (!canLock && !_busy) _chkLockHp.Checked = _chkLockMp.Checked = false;
        _chkLockHp.Enabled = _chkLockMp.Enabled = _numHpSet.Enabled = _numMpSet.Enabled = canLock;
        _btnScan.Enabled = _btnSaveDir.Enabled = false;
        _btnSoul.Enabled = canWrite && _lblSoulNow.Text != "未定位";
        _numItemSet.Enabled = _btnItemApply.Enabled = canWrite && SelectedLiveItem is not null;
        _btnRename.Enabled = !_busy && SelectedLiveItem?.Kind == LivePartyEditor.Kind.Item;
    }

    private static string FormatVital(int current, int? maximum)
        => maximum is int limit ? $"{current:N0} / {limit:N0}" : current.ToString("N0");

    private static string FormatLiveExperience(LiveActorReader.Snapshot actor)
    {
        if (actor.Experience is not int exp) return "--";
        if (actor.AtMaxLevel) return $"{exp:N0}（已满级）";
        return actor.NextLevelExperience is long next
            ? $"{exp:N0} / {next:N0}（还需 {Math.Max(0, next - exp):N0}）"
            : exp.ToString("N0");
    }

    private LivePartyEditor.ItemKey? SelectedLiveItem =>
        _lstItems.SelectedItems.Count == 1 && _lstItems.SelectedItems[0].Tag is LivePartyEditor.ItemKey key ? key : null;

    private void RenderLiveItems(List<LivePartyEditor.ItemStack> items)
    {
        _lblItemInfo.Text = $"共 {items.Count} 种物品";
        if (_liveItems.SequenceEqual(items)) return;

        var selected = SelectedLiveItem;
        _liveItems = items;
        _lstItems.BeginUpdate();
        try
        {
            _lstItems.Items.Clear();
            foreach (var entry in items)
            {
                string name = entry.Key.Kind == LivePartyEditor.Kind.Item
                    ? _names?.NameOf(entry.Key.Id, entry.Name) ?? entry.Name : entry.Name;
                var row = new ListViewItem([entry.Key.Id.ToString(), name, entry.Quantity.ToString(),
                    LivePartyEditor.KindName(entry.Key.Kind)]) { Tag = entry.Key };
                _lstItems.Items.Add(row);
                row.Selected = entry.Key == selected;
            }
        }
        finally { _lstItems.EndUpdate(); }
    }

    private void WriteLiveSouls()
    {
        bool written = _mem?.CanWrite == true && _liveActor is { } actor &&
            _liveParty?.WriteSouls(actor.Owner, (int)_numSoulSet.Value) == true;
        RefreshLive();
        SetStatus(written ? "灵魂已修改" : "写入失败，请确认当前角色和灵魂值", written ? Color.SeaGreen : Color.Firebrick);
    }

    private void WriteLiveItem()
    {
        bool written = _mem?.CanWrite == true && _liveActor is { } actor && SelectedLiveItem is { } item &&
            _liveParty?.WriteQuantity(actor.Owner, item, (int)_numItemSet.Value) == true;
        RefreshLive();
        SetStatus(written ? "物品数量已修改" : "写入失败，请确认当前背包与物品数量", written ? Color.SeaGreen : Color.Firebrick);
    }
}
