using System.Text.RegularExpressions;

namespace BlackSoulsTrainer;

internal sealed class LiveActorReader(RgssRuntime ruby)
{
    private static readonly Regex LevelIncrease = new(@"<レベル限界増加[:：]([+-]?\d+)>", RegexOptions.CultureInvariant);
    private static readonly Regex GrowthRate = new(@"<限界突破後補正[:：]([+-]?\d+)>", RegexOptions.CultureInvariant);
    private static readonly Regex ParamLimit = new(@"<限界変動[:：]([0-7]),([+-]?\d+)>", RegexOptions.CultureInvariant);
    private static readonly Regex ExpCorrection = new(@"<必要経験値補正[:：](\S+?),(\S+?)>", RegexOptions.CultureInvariant);

    private readonly RgssRuntime _ruby = ruby;
    private readonly Dictionary<int, FeatureData> _features = new();
    private int _featureGeneration;

    internal readonly record struct Identity(int Generation, int System, int Party, int Registry, int Actor, int ActorId);
    internal readonly record struct Vitals(long HpAddress, long MpAddress, int Hp, int Mp);
    internal sealed record Snapshot(Identity Owner, Vitals Health,
        string? Name, int Level, int ClassId, int? Experience, long? NextLevelExperience, bool AtMaxLevel,
        ParameterData? Parameters, double[]? CombatRates, int? SaveSlot);
    internal sealed record ParameterData(int BonusArray, ActorStats.Parameter[] Entries)
    {
        internal int this[int index] => Entries[index].Value;
    }
    private sealed record FeatureData(int MaxLevelIncrease, int OverLevelRate, int[] Limits,
        List<(int Index, double Rate)> Rates, List<(int Slot, double Rate)>? CombatRates);

    internal bool IsCurrent(Identity owner, Vitals addresses)
        => ReadIdentity() == owner &&
           _ruby.FieldAddress(owner.Actor, "@hp") == addresses.HpAddress &&
           _ruby.FieldAddress(owner.Actor, "@mp") == addresses.MpAddress;

    internal Identity? ReadIdentity()
    {
        if (!_ruby.RefreshRoots() ||
            _ruby.Constant("SceneManager") is not int sceneManager ||
            _ruby.ModuleVariable(sceneManager, "@scene") is not int scene ||
            _ruby.Type(scene) != 1 || _ruby.Word(scene + 4L) is not int sceneClass ||
            _ruby.Constant("Scene_Title") is not int titleClass || sceneClass == titleClass ||
            _ruby.Constant("Scene_Load") is not int loadClass || sceneClass == loadClass ||
            _ruby.Global("$game_system") is not int system || _ruby.Type(system) != 1 ||
            _ruby.Global("$game_party") is not int party || !RgssRuntime.Pointer(party) ||
            _ruby.Global("$game_actors") is not int registry || !RgssRuntime.Pointer(registry) ||
            _ruby.Integers(_ruby.Field(party, "@actors")) is not { } members)
            return null;

        var data = _ruby.Field(registry, "@data");
        foreach (int id in members.Take(4))
        {
            if (id > 0 && _ruby.ArrayItem(data, id) is int actor && RgssRuntime.Pointer(actor) &&
                _ruby.IntegerField(actor, "@actor_id") == id && _ruby.Field(actor, "@hidden") == 0 &&
                _ruby.ModuleVariable(sceneManager, "@scene") == scene &&
                _ruby.Global("$game_party") == party && _ruby.Global("$game_actors") == registry &&
                _ruby.Global("$game_system") == system)
                return new Identity(_ruby.Generation, system, party, registry, actor, id);
        }
        return null;
    }

    internal Snapshot? Read()
    {
        if (ReadIdentity() is not { } owner ||
            _ruby.FieldAddress(owner.Actor, "@hp") is not long hpAddress ||
            _ruby.FieldAddress(owner.Actor, "@mp") is not long mpAddress ||
            RgssRuntime.Fixnum(_ruby.Word(hpAddress)) is not (>= 0 and int hp) ||
            RgssRuntime.Fixnum(_ruby.Word(mpAddress)) is not (>= 0 and int mp) ||
            _ruby.IntegerField(owner.Actor, "@level") is not (> 0 and int level) ||
            _ruby.IntegerField(owner.Actor, "@class_id") is not (> 0 and int classId))
            return null;

        var addresses = new Vitals(hpAddress, mpAddress, hp, mp);
        if (_featureGeneration != owner.Generation)
        {
            _features.Clear();
            _featureGeneration = owner.Generation;
        }
        var rawExp = _ruby.HashValue(_ruby.Field(owner.Actor, "@exp"), GameMemory.EncodeFixnum(classId));
        int? experience = RgssRuntime.Fixnum(rawExp) is >= 0 and int exp ? exp : null;
        var actor = _ruby.ArrayItem(_ruby.Global("$data_actors"), owner.ActorId);
        var job = _ruby.ArrayItem(_ruby.Global("$data_classes"), classId);
        bool atMaxLevel = false;
        long? nextLevelExperience = null;
        ParameterData? parameters = null;
        double[]? combatRates = null;
        if (actor is int actorData && job is int classData &&
            ReadFeatures(owner.Actor, actorData, classData) is { } sources)
        {
            combatRates = ReadCombatRates(sources.Features);
            if (_ruby.IntegerField(actorData, "@max_level") is int maximum)
            {
                atMaxLevel = level >= maximum + sources.Features.Sum(f => f.MaxLevelIncrease);
                if (!atMaxLevel) nextLevelExperience = ReadNextLevelExperience(classData, level);
            }
            parameters = ReadParameters(owner.Actor, classData, level, sources);
        }

        string? name = _ruby.String(_ruby.Field(owner.Actor, "@name"));
        int? saveSlot = ReadSaveSlot(owner.System);
        return IsCurrent(owner, addresses) && _ruby.IntegerField(owner.Actor, "@level") == level &&
            _ruby.IntegerField(owner.Actor, "@class_id") == classId
            ? new Snapshot(owner, addresses, name, level, classId, experience, nextLevelExperience,
                atMaxLevel, parameters, combatRates, saveSlot)
            : null;
    }

    internal bool WriteVital(Snapshot snapshot, bool hp, int value)
    {
        int addressIndex = hp ? ActorStats.Mhp : ActorStats.Mmp;
        if (value < 0 || snapshot.Parameters is not { } parameters || parameters[addressIndex] < 0 ||
            !IsCurrent(snapshot.Owner, snapshot.Health) ||
            _ruby.IntegerField(snapshot.Owner.Actor, "@level") != snapshot.Level ||
            _ruby.IntegerField(snapshot.Owner.Actor, "@class_id") != snapshot.ClassId)
            return false;
        long address = hp ? snapshot.Health.HpAddress : snapshot.Health.MpAddress;
        int target = Math.Min(parameters[addressIndex], value);
        return RgssRuntime.Fixnum(_ruby.Word(address)) is >= 0 and int current &&
            (current == target || _ruby.TryReplaceFixnum(address, current, target));
    }

    internal int? WriteParameter(Identity owner, int index, int target)
    {
        if (index is < ActorStats.Atk or > ActorStats.Luk || Read() is not { } snapshot ||
            snapshot.Owner != owner || snapshot.Parameters is not { } parameters ||
            _ruby.WritableArrayItemAddress(parameters.BonusArray, index) is not long address)
            return null;

        var parameter = parameters.Entries[index];
        if (!double.IsFinite(parameter.Rate) || !double.IsFinite(parameter.Base)) return null;
        var (bonus, expected) = parameter.ClosestTo(target);
        if (!IsCurrent(owner, snapshot.Health) || _ruby.IntegerField(owner.Actor, "@level") != snapshot.Level ||
            _ruby.IntegerField(owner.Actor, "@class_id") != snapshot.ClassId ||
            _ruby.Field(owner.Actor, "@param_plus") != parameters.BonusArray ||
            _ruby.WritableArrayItemAddress(parameters.BonusArray, index) != address)
            return null;

        return _ruby.TryReplaceFixnum(address, parameter.Bonus, bonus) ? expected : null;
    }

    private int? ReadSaveSlot(int system)
    {
        if (_ruby.IntegerField(system, "@save_count") is not > 0 ||
            _ruby.Constant("DataManager") is not int manager)
            return null;

        return RgssRuntime.Fixnum(_ruby.ModuleVariable(manager, "@last_savefile_index")) is >= 0 and < 999 and int index
            ? index + 1 : null;
    }

    private (List<FeatureData> Features, int[] EquipBonus)? ReadFeatures(int actor, int actorData, int classData)
    {
        if (_ruby.Integers(_ruby.Field(actor, "@states")) is not { } states ||
            _ruby.Array(_ruby.Field(actor, "@equips")) is not { } slots ||
            _ruby.Constant("RPG") is not int rpg)
            return null;

        int? weaponClass = _ruby.Constant("Weapon", rpg), armorClass = _ruby.Constant("Armor", rpg);
        var objects = new List<int>();
        foreach (int id in states)
        {
            if (_ruby.ArrayItem(_ruby.Global("$data_states"), id) is not int state || !RgssRuntime.Pointer(state))
                return null;
            objects.Add(state);
        }
        objects.Add(actorData);
        objects.Add(classData);

        var equipBonus = new int[8];
        foreach (int slot in slots)
        {
            if (slot == RgssRuntime.Nil) continue;
            if (_ruby.IntegerField(slot, "@item_id") is not int id || id < 0) return null;
            if (id == 0) continue;
            int? kind = _ruby.Field(slot, "@class");
            string? database = kind is null or RgssRuntime.Nil ? null
                : kind == weaponClass ? "$data_weapons" : kind == armorClass ? "$data_armors" : null;
            if (database is null || _ruby.ArrayItem(_ruby.Global(database), id) is not int item ||
                _ruby.Integers(_ruby.Field(item, "@params"), 8) is not { } bonus) return null;
            for (int i = 0; i < 8; i++) equipBonus[i] += bonus[i];
            objects.Add(item);
        }

        var features = new List<FeatureData>(objects.Count);
        foreach (int obj in objects)
        {
            if (!_features.TryGetValue(obj, out var feature))
            {
                feature = ReadFeatureData(obj);
                if (feature is null) return null;
                if (feature.CombatRates is not null) _features.Add(obj, feature);
            }
            features.Add(feature);
        }
        return (features, equipBonus);
    }

    private FeatureData? ReadFeatureData(int obj)
    {
        if (_ruby.String(_ruby.Field(obj, "@note")) is not string note ||
            _ruby.Array(_ruby.Field(obj, "@features")) is not { } features)
            return null;

        int increase = ReadTag(LevelIncrease, note, 0);
        int growthRate = ReadTag(GrowthRate, note, 100);
        var limits = new int[8];
        foreach (string line in note.Split('\n'))
        {
            Match match = ParamLimit.Match(line);
            if (match.Success && int.TryParse(match.Groups[2].ValueSpan, out int limit))
                limits[match.Groups[1].ValueSpan[0] - '0'] += limit;
        }

        var rates = new List<(int, double)>();
        List<(int, double)>? combatRates = [];
        foreach (int feature in features)
        {
            if (_ruby.IntegerField(feature, "@code") is not int code) return null;
            if (code == ActorStats.ParameterRate)
            {
                if (_ruby.IntegerField(feature, "@data_id") is not (>= 0 and < 8 and int index) ||
                    _ruby.Number(_ruby.Field(feature, "@value")) is not double rate) return null;
                rates.Add((index, rate));
            }
            else if (combatRates is not null && code is ActorStats.ExtraParameter or ActorStats.SpecialParameter)
            {
                if (_ruby.IntegerField(feature, "@data_id") is not int index)
                {
                    combatRates = null;
                    continue;
                }
                int slot = System.Array.FindIndex(ActorStats.CombatRates, entry => entry.Code == code && entry.Index == index);
                if (slot < 0) continue;
                if (_ruby.Number(_ruby.Field(feature, "@value")) is double rate)
                    combatRates.Add((slot, rate));
                else
                    combatRates = null;
            }
        }
        return new FeatureData(increase, growthRate, limits, rates, combatRates);
    }

    private static int ReadTag(Regex pattern, string note, int fallback)
        => int.TryParse(pattern.Match(note).Groups[1].ValueSpan, out int value) ? value : fallback;

    private static double[]? ReadCombatRates(List<FeatureData> sources)
    {
        var values = ActorStats.CombatRates.Select(stat => stat.Code == ActorStats.SpecialParameter ? 1.0 : 0.0).ToArray();
        foreach (var source in sources)
        {
            if (source.CombatRates is not { } rates) return null;
            foreach (var (slot, rate) in rates)
            {
                if (ActorStats.CombatRates[slot].Code == ActorStats.SpecialParameter)
                    values[slot] *= rate;
                else
                    values[slot] += rate;
            }
        }
        return values;
    }

    private ParameterData? ReadParameters(int actor, int classData, int level,
        (List<FeatureData> Features, int[] EquipBonus) sources)
    {
        var table = _ruby.Field(classData, "@params");
        if (_ruby.ClassParameters(table, Math.Min(level, 99)) is not { } current ||
            _ruby.Field(actor, "@param_plus") is not int bonusArray ||
            _ruby.Integers(bonusArray, 8) is not { } added ||
            _ruby.Integers(_ruby.Field(actor, "@buffs"), 8) is not { } buffs)
            return null;
        var previous = level > 99 ? _ruby.ClassParameters(table, 98) : current;
        if (previous is null) return null;

        var rates = Enumerable.Repeat(1.0, 8).ToArray();
        foreach (var feature in sources.Features)
            foreach (var (index, rate) in feature.Rates)
                rates[index] *= rate;
        int growthRate = 100 + sources.Features.Sum(f => f.OverLevelRate - 100);
        var entries = Enumerable.Range(0, 8).Select(i => ActorStats.CreateParameter(i, level, current[i], previous[i],
            added[i], sources.EquipBonus[i], growthRate, rates[i], buffs[i], sources.Features.Sum(f => f.Limits[i]))).ToArray();
        return new ParameterData(bonusArray, entries);
    }

    private long? ReadNextLevelExperience(int classData, int level)
    {
        if (_ruby.Integers(_ruby.Field(classData, "@exp_params"), 4) is not { } curve ||
            _ruby.String(_ruby.Field(classData, "@note")) is not string note || level == int.MaxValue)
            return null;
        int next = level + 1;
        long correction = 0;
        foreach (Match match in ExpCorrection.Matches(note))
        {
            if (!int.TryParse(match.Groups[1].ValueSpan, out int start)) return null;
            if (next < start) continue;
            if (!int.TryParse(match.Groups[2].ValueSpan, out int amount)) return null;
            correction += (next - (long)start + 1) * amount;
        }
        return ActorStats.ExperienceForLevel(next, curve, correction);
    }
}
