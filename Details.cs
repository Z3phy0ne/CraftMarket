using Dalamud.Bindings.ImGui;
using System.Text;

namespace CraftMarket;

public sealed partial class Plugin
{
    void Detail()
    {
        if (selected is not { } p)
        {
            ImGui.TextWrapped("Select a recipe in Catalog or Opportunities.");
            return;
        }
        var result = Result.Calculate(p, prices, hq, fee);
        ImGui.TextColored(Mint, $"{catalog.Name(p.Id)}  × {p.Yield}   /   {(hq ? "HQ" : "NQ")}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy name")) ImGui.SetClipboardText(catalog.Name(p.Id));
        ImGui.SameLine();
        ImGui.BeginDisabled(scan != null);
        if (ImGui.SmallButton("Refresh prices")) Start([p], true);
        ImGui.EndDisabled();
        ImGui.TextWrapped($"{p.Profession} Lv. {p.Level} (your level: {levels[p.Job]})   ·   Stars: {p.Stars}   ·   Difficulty: {p.Difficulty}   ·   Craftsmanship: {p.Craftsmanship}   ·   Control: {p.Control}");
        if (p.Book.Length > 0 || p.Specialist || p.Expert)
            ImGui.TextColored(Gold, p.Book + (p.Specialist ? "  Specialist" : "") + (p.Expert ? "  Expert" : ""));
        if (hq && !p.Hq) ImGui.TextColored(Gold, "This recipe cannot produce HQ items. Turn off HQ output.");
        var s = result.Sale;
        if (s != null)
        {
            ImGui.TextWrapped($"Per unit   /   Lowest listing: {(s.Listing > 0 ? Gil(s.Listing) : "–")}   ·   Average: {(s.Average > 0 ? s.Average.ToString("N0") : "–")}   ·   Last sale: {(s.Last > 0 ? Gil(s.Last) : "–")} ({Age(s.When)})   ·   {s.Daily:N2} units/day");
            if (s.Listing == 0) ImGui.TextColored(Gold, "No active listing. The estimate uses sales history only.");
        }
        ImGui.TextColored(result.Profit > 0 ? Mint : Gold, $"Per craft   /   Cost: {Gil(result.Cost)}   ·   Profit: {Gil(result.Profit)} gil   ·   Oldest data: {Age(result.Oldest)}");
        ImGui.TextWrapped("The estimated sale price is the average sale price capped at the lowest listing. Costs include the market value of materials you own. HQ estimates assume a successful HQ craft.");
        ImGui.SetNextItemWidth(110);
        ImGui.InputInt("Crafts", ref batches);
        batches = Math.Clamp(batches, 1, 999);
        ImGui.SameLine();
        if (ImGui.Button("Add to list")) basket[p] = Math.Min(999, basket.GetValueOrDefault(p) + batches);
        ImGui.SameLine(); ImGui.TextUnformatted($"On list: {basket.GetValueOrDefault(p)}   ·   Estimated total profit: {Gil(result.Profit * batches)}");
        ImGui.Separator();
        ImGui.TextDisabled("Expand a material to see sources and recipes. Each branch shows your full inventory count.");
        if (ImGui.BeginChild("parts"))
            Ingredients(p, batches, new HashSet<uint> { p.Id });
        ImGui.EndChild();
    }

    void Ingredients(Plan plan, long count, HashSet<uint> path)
    {
        int index = 0;
        foreach (var part in plan.Parts)
        {
            ImGui.PushID(index++);
            var need = count * part.Count;
            var id = part.Id;
            var have = owned.GetValueOrDefault(id);
            var q = prices.GetValueOrDefault(id);
            var price = q?.Buy > 0 ? $"{Gil(q.Buy)} gil each · {Age(q.Uploaded)}" : "no price";
            if (ImGui.TreeNode($"{catalog.Name(id)}   × {need}   /   owned: {have}   /   {price}###part"))
            {
                if (ImGui.SmallButton("Copy")) ImGui.SetClipboardText(catalog.Name(id));
                ImGui.SameLine();
                if (ImGui.SmallButton("Copy Garland Tools link"))
                    ImGui.SetClipboardText($"https://www.garlandtools.org/db/#item/{id}");
                if (catalog.Tradable.Contains(id)) ImGui.TextUnformatted("Market Board");
                if (catalog.Sources.TryGetValue(id, out var sources))
                    foreach (var line in sources) ImGui.TextWrapped(line);
                if (catalog.Recipes.TryGetValue(id, out var recipes) && path.Count < 10 && path.Add(id))
                {
                    foreach (var sub in recipes)
                    {
                        var times = (need + sub.Yield - 1) / sub.Yield;
                        var cost = Result.Calculate(sub, prices, false, fee).Cost;
                        if (ImGui.TreeNode($"{sub.Profession} Lv. {sub.Level} · {times} crafts × {sub.Yield} units · cost {Gil(cost * times)}##{sub.RecipeId}"))
                        {
                            if (sub.Book.Length > 0) ImGui.TextUnformatted(sub.Book);
                            Ingredients(sub, times, path);
                            ImGui.TreePop();
                        }
                    }
                    path.Remove(id);
                }
                else if (sources == null)
                    ImGui.TextWrapped("Check Garland Tools for other sources, drops and exchanges.");
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }

    void Shopping()
    {
        if (basket.Count == 0)
        {
            ImGui.TextWrapped("Add recipes from the Recipe tab. The list combines direct ingredients and subtracts items and crystals in your inventory.");
            return;
        }
        ImGui.BeginDisabled(scan != null);
        if (ImGui.Button("Refresh list prices")) Start(basket.Keys, true);
        ImGui.EndDisabled();
        ImGui.SameLine();
        bool copy = ImGui.Button("Copy missing items");
        ImGui.Separator();
        if (ImGui.BeginChild("shopping"))
        {
            foreach (var pair in basket.ToArray())
            {
                var p = pair.Key;
                ImGui.PushID((int)p.RecipeId);
                if (ImGui.SmallButton("Remove")) basket.Remove(p);
                ImGui.SameLine();
                if (ImGui.SmallButton("Details")) { selected = p; batches = pair.Value; Switch(2); }
                ImGui.SameLine(); ImGui.TextUnformatted($"{pair.Value}× {p.Profession}  /  {catalog.Name(p.Id)}  →  {p.Yield * pair.Value} units");
                ImGui.PopID();
            }
            ImGui.Separator();
            long? total = 0;
            var text = new StringBuilder();
            foreach (var part in ShoppingList.Missing(basket, owned).OrderBy(x => catalog.Name(x.Id)))
            {
                var price = prices.GetValueOrDefault(part.Id)?.Buy;
                long? cost = price > 0 ? price * part.Count : null;
                total += cost;
                var line = $"{part.Count}× {catalog.Name(part.Id)}";
                text.AppendLine(line);
                ImGui.TextUnformatted($"{line}   /   {Gil(cost)} gil");
            }
            if (copy) ImGui.SetClipboardText(text.ToString());
            ImGui.TextColored(Mint, total == null ? "Some prices are missing. Total unavailable." : $"Remaining cost: {Gil(total)} gil");
        }
        ImGui.EndChild();
    }
}

