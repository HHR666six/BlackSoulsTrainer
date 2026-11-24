namespace BlackSoulsTrainer;

internal sealed class LivePartyEditor(RgssRuntime ruby, LiveActorReader actors)
{
    internal const int MaxSouls = 99_999_999;
    internal const int MaxQuantity = 99;
    private const int KarmaVariable = 38;

    internal enum Kind { Item, Weapon, Armor }
    internal enum Category { Ordinary, SkillBook, Weapon, Equipment, KeyItem }
    internal readonly record struct ItemKey(Kind Kind, int Id);
    internal sealed record ItemStack(ItemKey Key, string Name, int Quantity);
    internal sealed record CatalogItem(ItemKey Key, string Name, Category Category, int Limit);

    private static readonly (Kind Kind, string Field, string Database)[] Containers =
    [
        (Kind.Item, "@items", "$data_items"),
        (Kind.Weapon, "@weapons", "$data_weapons"),
        (Kind.Armor, "@armors", "$data_armors")
    ];
    private readonly Dictionary<ItemKey, string> _names = new();
    private int _nameGeneration;
    private List<CatalogItem>? _catalog;

    private void RefreshGeneration(int generation)
    {
        if (_nameGeneration == generation) return;
        _names.Clear();
        _catalog = null;
        _nameGeneration = generation;
    }

    internal List<CatalogItem>? ReadCatalog(LiveActorReader.Identity owner)
    {
        RefreshGeneration(owner.Generation);
        if (_catalog is not null) return _catalog;
        var catalog = new List<CatalogItem>();
        foreach (var (kind, _, database) in Containers)
        {
            if (ruby.Array(ruby.Global(database)) is not { } entries) return null;
            for (int id = 1; id < entries.Length; id++)
            {
                int item = entries[id];
                if (ruby.IntegerField(item, "@id") != id ||
                    ruby.String(ruby.Field(item, "@name"))?.Trim() is not { Length: > 0 } name)
                    continue;
                var category = kind switch
                {
                    Kind.Weapon => Category.Weapon,
                    Kind.Armor => Category.Equipment,
                    _ => ClassifyItem(item)
                };
                bool reusableEvent = kind == Kind.Item && ruby.Field(item, "@consumable") == RgssRuntime.False &&
                    ruby.Array(ruby.Field(item, "@effects"))?.Any(effect => ruby.IntegerField(effect, "@code") == 44) == true;
                int limit = category == Category.KeyItem || reusableEvent ? 1 : MaxQuantity;
                var key = new ItemKey(kind, id);
                catalog.Add(new CatalogItem(key, name, category, limit));
                _names[key] = name;
            }
        }
        return actors.ReadIdentity() == owner ? _catalog = catalog : null;
    }

    private Category ClassifyItem(int item)
    {
        if (ruby.IntegerField(item, "@itype_id") == 2) return Category.KeyItem;
        return ruby.Array(ruby.Field(item, "@effects"))?.Any(effect => ruby.IntegerField(effect, "@code") == 43) == true
            ? Category.SkillBook : Category.Ordinary;
    }

    internal int? ReadSouls(LiveActorReader.Identity owner) => ruby.IntegerField(owner.Party, "@gold");

    internal int? ReadKarma()
    {
        if (ruby.Global("$game_variables") is not int variables) return null;
        int? raw = ruby.ArrayItem(ruby.Field(variables, "@data"), KarmaVariable, RgssRuntime.Nil);
        return raw is RgssRuntime.Nil or RgssRuntime.False ? 0 : RgssRuntime.Fixnum(raw);
    }

    internal bool CanWriteKarma() =>
        ruby.Global("$game_variables") is int variables &&
        ruby.WritableArrayItemAddress(ruby.Field(variables, "@data"), KarmaVariable) is not null;

    internal bool WriteKarma(LiveActorReader.Identity owner, int value)
    {
        if (value is < 0 or > GameMemory.MaxFixnum || actors.ReadIdentity() != owner ||
            ruby.Global("$game_variables") is not int variables || ruby.Global("$game_map") is not int map)
            return false;
        int? data = ruby.Field(variables, "@data");
        if (ruby.WritableArrayItemAddress(data, KarmaVariable) is not long address ||
            ruby.Word(address) is not int previous ||
            (previous is not (RgssRuntime.Nil or RgssRuntime.False) && RgssRuntime.Fixnum(previous) is null) ||
            ruby.FieldAddress(map, "@need_refresh") is not long refreshAddress ||
            ruby.Word(refreshAddress) is not (int refresh and (RgssRuntime.False or RgssRuntime.True or RgssRuntime.Nil)))
            return false;
        int target = GameMemory.EncodeFixnum(value);
        if (!IsCurrent() || !ruby.TryReplaceWord(address, previous, target)) return false;
        if (IsCurrent() && ruby.TryReplaceWord(refreshAddress, refresh, RgssRuntime.True)) return true;
        if (IsCurrent()) ruby.TryReplaceWord(address, target, previous);
        return false;

        bool IsCurrent() => actors.ReadIdentity() == owner && ruby.Global("$game_variables") == variables &&
            ruby.Global("$game_map") == map && ruby.Field(variables, "@data") == data &&
            ruby.WritableArrayItemAddress(data, KarmaVariable) == address &&
            ruby.FieldAddress(map, "@need_refresh") == refreshAddress;
    }

    internal List<ItemStack> ReadInventory(LiveActorReader.Identity owner)
    {
        RefreshGeneration(owner.Generation);
        var result = new List<ItemStack>();
        foreach (var (kind, field, database) in Containers)
        {
            foreach (var entry in ruby.HashEntries(ruby.Field(owner.Party, field)))
            {
                if (RgssRuntime.Fixnum(entry.Key) is not (> 0 and int id) ||
                    RgssRuntime.Fixnum(entry.Value) is not (> 0 and int amount))
                    continue;
                var key = new ItemKey(kind, id);
                if (!_names.TryGetValue(key, out string? name))
                {
                    int? item = ruby.ArrayItem(ruby.Global(database), id);
                    string? decoded = item is int obj && ruby.IntegerField(obj, "@id") == id
                        ? ruby.String(ruby.Field(obj, "@name")) : null;
                    if (!string.IsNullOrWhiteSpace(decoded)) _names[key] = decoded;
                    name = !string.IsNullOrWhiteSpace(decoded) ? decoded :
                        kind == Kind.Item ? ItemTable.NameOf(id) : $"{KindName(kind)} #{id}";
                }
                result.Add(new ItemStack(key, name, amount));
            }
        }
        return result.OrderBy(item => item.Key.Kind).ThenBy(item => item.Key.Id).ToList();
    }

    internal bool WriteSouls(LiveActorReader.Identity owner, int amount)
    {
        if (amount is < 0 or > MaxSouls || actors.ReadIdentity() != owner ||
            ruby.FieldAddress(owner.Party, "@gold") is not long address ||
            RgssRuntime.Fixnum(ruby.Word(address)) is not (>= 0 and int previous) ||
            actors.ReadIdentity() != owner || ruby.FieldAddress(owner.Party, "@gold") != address)
            return false;
        return ruby.TryReplaceFixnum(address, previous, amount);
    }

    internal bool WriteQuantity(LiveActorReader.Identity owner, ItemKey key, int amount)
    {
        if (amount is < 1 or > MaxQuantity || key.Id is < 1 or > 16384 ||
            (uint)key.Kind >= Containers.Length || actors.ReadIdentity() != owner)
            return false;

        string field = Containers[(int)key.Kind].Field;
        int? hash = ruby.Field(owner.Party, field);
        int encodedKey = GameMemory.EncodeFixnum(key.Id);
        foreach (var entry in ruby.HashEntries(hash))
        {
            if (entry.Key != encodedKey || RgssRuntime.Fixnum(entry.Value) is not (> 0 and int previous)) continue;
            if (actors.ReadIdentity() != owner || ruby.Field(owner.Party, field) != hash ||
                !ruby.HashEntries(hash).Any(current => current.Key == encodedKey &&
                    current.ValueAddress == entry.ValueAddress && current.Value == entry.Value))
                return false;
            return ruby.TryReplaceFixnum(entry.ValueAddress, previous, amount);
        }
        return false;
    }

    internal static string KindName(Kind kind) => kind switch
    {
        Kind.Weapon => "武器",
        Kind.Armor => "防具",
        _ => "道具"
    };

    internal static string CategoryName(Category category) => category switch
    {
        Category.SkillBook => "技能书",
        Category.Weapon => "武器",
        Category.Equipment => "防具",
        Category.KeyItem => "关键道具",
        _ => "普通道具"
    };
}
