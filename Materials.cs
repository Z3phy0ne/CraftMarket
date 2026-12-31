using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using System.Numerics;
using System.IO;
using System.Text.Json;

namespace CraftMarket;

public sealed partial class Plugin
{
    bool PickItem(string label, ref uint item, IEnumerable<uint> ids)
    {
        bool change = false;
        ImGui.SetNextItemWidth(18 * U);
        if (ImGui.BeginCombo(label, item == 0 ? "Select an item" : catalog.Name(item)))
        {
            foreach (var id in ids.Distinct().OrderBy(catalog.Name))
                if (ImGui.Selectable(catalog.Name(id) + "##" + id, id == item)) { item = id; change = true; }
            ImGui.EndCombo();
        }
        return change;
    }
    IEnumerable<uint> Inputs() => Sourcing.Dependencies(Work().Keys.Concat(Focus().Keys), catalog.Recipes);
    Rule draft = new();
    uint editItem;
    void Materials()
    {
        var products = Work().Keys.Concat(Focus().Keys).Select(x => x.Id).ToHashSet();
        var ids = Inputs().Where(i => !products.Contains(i)).Concat(Rules.Keys).Distinct().ToArray();
        if (material != 0 && !ids.Contains(material) && !catalog.Names.ContainsKey(material)) material = 0;
        if (material == 0) material = ids.FirstOrDefault();
        PickItem("Material", ref material, ids);
        if (material == 0) { Note("Choose a recipe or a shopping list first."); return; }
        var id = material; var rule = Deep.RuleFor(id);
        if (editItem != id) { editItem = id; draft = rule; }
        int route = draft.Source == null ? 0 : (int)draft.Source + 1;
        Toggle("Apply to all plans for this character", ref global);
        Select("Source", ref route, ["Automatic", "NPC vendor", "Market Board", "Craft", "Gather"]);
        var reserve = draft.Reserve; var quality = draft.Hq; var recipe = draft.Recipe;
        Num("Reserve in inventory", ref reserve, 0, 999999); ImGui.SameLine(); Toggle("Require HQ input", ref quality);
        if (quality) Note("Only HQ stock and HQ listings count. HQ output cannot be guaranteed from crafting.");
        var jobs = Work();
        if (!Sourcing.Dependencies(jobs.Keys, catalog.Recipes).Contains(id)) jobs = Focus();
        var before = Prepare(jobs);
        var count = Math.Max(1, before.Lines.Where(x => x.Key.Id == id).Sum(x => x.Value) + before.Crafts.Where(x => x.Key.Id == id).Sum(x => x.Value * x.Key.Yield));
        if (catalog.Recipes.TryGetValue(id, out var recipes))
        {
            foreach (var r in recipes)
            {
                var n = (count + r.Yield - 1) / r.Yield;
                if (Btn($"{r.Profession} Lv. {r.Level} / {n} crafts / {Gil(Deep.Make(r, n).Cost)} gil / {n * r.Yield - count} extra##{r.RecipeId}"))
                { route = 3; recipe = r.RecipeId; }
            }
        }
        if (route != 3) recipe = 0;
        var proposed = new Rule(route == 0 ? null : (Route)(route - 1), recipe, reserve, quality);
        draft = proposed;
        var testRules = Rules; testRules[id] = proposed;
        var trial = Engine(testRules);
        var after = trial.Prepare(jobs, Stock(trial));
        Note($"Preview  /  spend {Gil(before.Cash)} -> {Gil(after.Cash)}   /   subcrafts {before.Crafts.Values.Sum()} -> {after.Crafts.Values.Sum()}   /   gather {Gathered(before)} -> {Gathered(after)}");
        if (after.Missing.Count > 0) Note("Conflict or missing price: " + string.Join(", ", after.Missing.Keys.Select(catalog.Name)));
        if (Btn("Apply rule"))
        {
            if (global) { ws.Rules[id] = proposed; ws.Local.Remove(id); } else ws.Local[id] = proposed;
            Changed();
        }
        if (Next("Cancel changes")) draft = rule;
        if (Next("Reset this material")) { (global ? ws.Rules : ws.Local).Remove(id); editItem = 0; Changed(); }
        ImGui.SameLine(); Note(ws.Local.ContainsKey(id) ? "Plan override" : ws.Rules.ContainsKey(id) ? "Character rule" : "Default");
        Title("Source comparison   /   " + count + " units");
        foreach (var source in new[] { Route.Vendor, Route.Market, Route.Craft, Route.Gather })
        {
            var map = Rules; map[id] = proposed with { Source = source, Recipe = 0 };
            var c = Engine(map).Best(id, count);
            Note($"{SourceName(source)}  /  {(c.Route != source ? "Unavailable" : Gil(c.Cost) + " gil value")}");
        }
        if (catalog.Vendors.Offers.TryGetValue(id, out var offers))
        {
            VendorsFor(id);
            foreach (var v in offers.Where(x => x.Place != null && !x.Restricted).DistinctBy(x => (x.Name, x.Place!.Zone)))
            {
                ImGui.PushID(v.Name + v.Place!.Zone);
                if (Flag("Exclude " + v.Name, ws.Exclude, v.Name) | Flag("Exclude " + v.Place.Zone, ws.Exclude, v.Place.Zone)) ReloadShops();
                ImGui.PopID();
            }
        }
        foreach (var key in ws.Exclude.ToArray()) if (Btn("Allow " + key)) { ws.Exclude.Remove(key); ReloadShops(); }
        Title("Active rules");
        foreach (var pair in Rules) if (Btn($"{catalog.Name(pair.Key)}   {pair.Value.Source?.ToString() ?? "Auto"}   reserve {pair.Value.Reserve}##{pair.Key}")) material = pair.Key;
    }
    static int Gathered(Supplies s) => s.Lines.Where(x => x.Key.Route == Route.Gather).Sum(x => x.Value);
}
