using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace CraftMarket;

record Part(uint Id, int Count);
record Plan(uint RecipeId, uint Id, int Yield, int Job, int Level, int Stars, string Book,
    bool Expert, bool Specialist, bool Hq, int Craftsmanship, int Control, Part[] Parts)
{
    public string Profession => Catalog.Jobs[Job];
    public int Difficulty => Level + Stars * 7 + Parts.Length * 2 + (Book.Length > 0 ? 10 : 0)
        + (Specialist ? 15 : 0) + (Expert ? 40 : 0);
}

sealed class Catalog
{
    public static readonly string[] Jobs = ["CRP", "BSM", "ARM", "GSM", "LTW", "WVR", "ALC", "CUL"];
    public readonly Dictionary<uint, string> Names = [];
    public readonly Dictionary<uint, string> Worlds = [];
    public readonly Dictionary<uint, List<Plan>> Recipes = [];
    public readonly Dictionary<uint, HashSet<string>> Sources = [];
    public readonly HashSet<uint> Tradable = [];
    public readonly HashSet<uint> GatheringItems = [];
    public readonly List<Plan> All = [];
    public string Name(uint id) => Names.GetValueOrDefault(id) ?? $"#{id}";

    void Source(uint id, string info)
    {
        if (id == 0) return;
        if (!Sources.TryGetValue(id, out var set)) Sources[id] = set = [];
        set.Add(info);
    }

    public Catalog(ExcelModule data)
    {
        foreach (var w in data.GetSheet<World>())
            if (w.IsPublic) Worlds[w.RowId] = w.Name.ExtractText();
        foreach (var i in data.GetSheet<Item>(Lumina.Data.Language.English))
        {
            if (i.RowId == 0 || i.Name.IsEmpty) continue;
            Names[i.RowId] = i.Name.ExtractText();
            if (!i.IsUntradable && i.ItemSearchCategory.RowId > 0) Tradable.Add(i.RowId);
        }

        foreach (var r in data.GetSheet<Recipe>(Lumina.Data.Language.English))
        {
            var id = r.ItemResult.RowId;
            if (!Names.ContainsKey(id) || r.AmountResult == 0 || r.CraftType.RowId >= 8) continue;
            var parts = new List<Part>();
            for (int j = 0; j < r.Ingredient.Count; j++)
                if (r.AmountIngredient[j] > 0 && r.Ingredient[j].RowId > 0)
                    parts.Add(new(r.Ingredient[j].RowId, r.AmountIngredient[j]));
            if (parts.Count == 0) continue;
            var lv = r.RecipeLevelTable.Value;
            var book = r.SecretRecipeBook.RowId == 0 ? "" : r.SecretRecipeBook.Value.Name.ExtractText();
            var plan = new Plan(r.RowId, id, r.AmountResult, (int)r.CraftType.RowId, lv.ClassJobLevel,
                lv.Stars, book, r.IsExpert, r.IsSpecializationRequired, r.CanHq && r.ItemResult.Value.CanBeHq,
                r.RequiredCraftsmanship, r.RequiredControl, parts.ToArray());
            if (!Recipes.TryGetValue(id, out var list)) Recipes[id] = list = [];
            list.Add(plan);
            if (Tradable.Contains(id)) All.Add(plan);
        }

        var gather = data.GetSheet<GatheringItem>().ToDictionary(g => g.RowId, g => g.Item.RowId);
        // GatheringItem covers mining and botany, including hidden nodes.
        GatheringItems.UnionWith(gather.Values.Where(Names.ContainsKey));
        var points = new Dictionary<uint, string>();
        foreach (var p in data.GetSheet<GatheringPoint>(Lumina.Data.Language.English))
        {
            if (p.TerritoryType.RowId <= 1 || p.GatheringPointBase.RowId == 0) continue;
            var b = p.GatheringPointBase.Value;
            var job = b.GatheringType.RowId switch { 0 or 1 => "MIN", 2 or 3 => "BTN", 4 or 5 => "FSH", _ => "Gathering" };
            var zone = p.TerritoryType.Value.PlaceName.Value.Name.ExtractText();
            if (zone.Length == 0) continue;
            var label = $"{job} {b.GatheringLevel} · {zone}";
            points[p.RowId] = label;
            foreach (var entry in b.Item) Source(gather.GetValueOrDefault(entry.RowId), label);
        }
        foreach (var group in data.GetSubrowSheet<GatheringItemPoint>())
            foreach (var entry in group)
                if (points.TryGetValue(entry.GatheringPoint.RowId, out var label))
                    Source(gather.GetValueOrDefault(entry.RowId), label);
        foreach (var f in data.GetSheet<FishParameter>(Lumina.Data.Language.English))
            if (f.FishingSpot.RowId != 0)
                Source(f.Item.RowId, "FSH · " + f.FishingSpot.Value.PlaceName.Value.Name.ExtractText());
        var shops = data.GetSubrowSheet<GilShopItem>();
        var vendors = new Dictionary<uint, HashSet<string>>();
        foreach (var group in shops)
            foreach (var entry in group) vendors.TryAdd(entry.RowId, []);
        var residents = data.GetSheet<ENpcResident>(Lumina.Data.Language.English);
        foreach (var npc in data.GetSheet<ENpcBase>())
            foreach (var shop in npc.ENpcData)
                if (shop.RowId != 0 && vendors.TryGetValue(shop.RowId, out var names)
                    && residents.TryGetRow(npc.RowId, out var resident))
                {
                    var name = resident.Singular.ExtractText();
                    if (name.Length > 0) names.Add(name);
                }
        foreach (var group in shops)
            foreach (var g in group)
                if (g.Item.RowId > 0 && !g.IsHQ)
                {
                    Source(g.Item.RowId, $"NPC · {g.Item.Value.PriceMid:N0} gil (requirements may apply)");
                    foreach (var name in vendors[g.RowId]) Source(g.Item.RowId, "NPC · " + name);
                }
    }
}

static class ShoppingList
{
    public static IEnumerable<Part> Missing(Dictionary<Plan, int> basket, Dictionary<uint, int> owned)
    {
        var totals = new Dictionary<uint, int>();
        foreach (var pair in basket)
            foreach (var part in pair.Key.Parts)
                totals[part.Id] = totals.GetValueOrDefault(part.Id) + pair.Value * part.Count;
        foreach (var pair in totals)
        {
            int need = pair.Value - owned.GetValueOrDefault(pair.Key);
            if (need > 0) yield return new(pair.Key, need);
        }
    }
}
