using Dalamud.Bindings.ImGui;
using System.Text;
using System.Numerics;
using Dalamud.Interface;

namespace CraftMarket;

public sealed partial class Plugin
{
    static void Metric(string title, string value, Vector4 color)
    {
        ImGui.TableNextColumn();
        var a = ImGui.GetCursorScreenPos();
        var width = Width;
        var card = ImGui.GetWindowDrawList();
        var size = new Vector2(width, 3.98f * U);
        card.AddRectFilled(a, a + size, Color(RGB(0x0D2945)), .5f * U);
        card.AddRect(a, a + size, Color(Rim), .5f * U);
        card.AddRectFilled(a + new Vector2(0, .64f * U), a + new Vector2(.19f * U, 3.34f * U), Color(color), .09f * U);
        card.AddText(a + new Vector2(.88f * U, .65f * U), Color(Soft), title);
        card.AddText(a + new Vector2(.88f * U, 2.2f * U), Color(color), value);
        ImGui.Dummy(size);
    }

    void Detail()
    {
        if (selected is not { } p)
        {
            Empty(FontAwesomeIcon.Hammer, "No recipe selected", "Select a recipe in Catalog or Opportunities to see its materials and market history.");
            if (ImGui.Button("Browse catalog")) Switch(1);
            return;
        }
        var result = Result.Calculate(p, prices, hq, fee);
        if (ImGui.Button("< Back")) Switch(previousList);
        ImGui.SameLine();
        Section(FontAwesomeIcon.Hammer, catalog.Name(p.Id), $"× {p.Yield}  ·  {(hq ? "HQ" : "NQ")}");
        if (ImGui.GetCursorScreenPos().X + Width - ImGui.GetItemRectMax().X > 17 * U) ImGui.SameLine();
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
        if (ImGui.BeginTable("summary", 4, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            Metric("Unit price", s?.Estimate > 0 ? $"{Gil(s.Estimate)} gil" : "-", Gold);
            Metric("Cost per craft", result.Cost is null ? "-" : $"{Gil(result.Cost)} gil", Cyan);
            Metric("Profit per craft", result.Profit is null ? "-" : $"{Gil(result.Profit)} gil", result.Profit > 0 ? Mint : Amber);
            Metric("Units sold / day", s?.Daily.ToString("N2") ?? "-", Cyan);
            ImGui.EndTable();
        }
        if (s != null)
        {
            ImGui.TextWrapped($"Per unit   /   Lowest listing: {(s.Listing > 0 ? Gil(s.Listing) : "-")}   ·   Average: {(s.Average > 0 ? s.Average.ToString("N0") : "-")}   ·   Last sale: {(s.Last > 0 ? Gil(s.Last) : "-")} ({Age(s.When)})");
            if (s.Listing == 0) ImGui.TextColored(Gold, "No active listing. The estimate uses sales history only.");
        }
        ImGui.TextColored(Soft, $"Oldest price: {Age(result.Oldest)}");
        ImGui.SameLine();
        if (ImGui.SmallButton("How estimates work")) ImGui.OpenPopup("estimates");
        if (ImGui.BeginPopup("estimates"))
        {
            ImGui.PushTextWrapPos(30 * U);
            ImGui.TextUnformatted("The average sale price is capped at the lowest listing. Costs include the market value of materials you own. HQ estimates assume a successful HQ craft.");
            ImGui.PopTextWrapPos();
            ImGui.EndPopup();
        }
        Rule();
        ImGui.SetNextItemWidth(7 * U);
        ImGui.InputInt("Crafts", ref batches);
        batches = Math.Clamp(batches, 1, 999);
        ImGui.SameLine();
        if (Primary("Add to list"))
        {
            basket[p] = Math.Min(999, basket.GetValueOrDefault(p) + batches);
            if (gatherReport?.Recipe == null) gatherReport = null;
        }
        ImGui.SameLine();
        GatherButton(p);
        ImGui.SameLine();
        ImGui.TextUnformatted($"On list: {basket.GetValueOrDefault(p)}   ·   Profit: {Gil(result.Profit * batches)}");
        GatherFeedback(p);
        ImGui.Separator();
        Section(FontAwesomeIcon.BoxOpen, "Materials", "Expand for sources and recipes. Each branch shows your full inventory.");

        if (ImGui.BeginChild("parts", Vector2.Zero, true))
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
            ImGui.PushStyleColor(ImGuiCol.Text, have >= need ? Mint : Paper);
            bool expanded = ImGui.TreeNodeEx($"{catalog.Name(id)}  × {need}    ·    Owned: {have}    ·    {price}###part", ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.FramePadding);
            ImGui.PopStyleColor();
            if (expanded)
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
            Empty(FontAwesomeIcon.ShoppingBasket, "Your shopping list is empty", "Add a recipe to combine ingredients and subtract the items and crystals in your inventory.");
            if (ImGui.Button("Browse catalog")) Switch(1);
            return;
        }
        ImGui.BeginDisabled(scan != null);
        if (ImGui.Button("Refresh list prices")) Start(basket.Keys, true);
        ImGui.EndDisabled();
        ImGui.SameLine();
        bool copy = Primary("Copy missing items");
        ImGui.SameLine();
        GatherButton(null);
        GatherFeedback(null);
        ImGui.Separator();
        if (ImGui.BeginChild("shopping", Vector2.Zero, true))
        {
            Section(FontAwesomeIcon.Hammer, "Planned crafts", basket.Count == 1 ? "1 recipe" : $"{basket.Count} recipes");
            foreach (var pair in basket.ToArray())
            {
                var p = pair.Key;
                ImGui.PushID((int)p.RecipeId);
                if (ImGui.SmallButton("Remove"))
                {
                    basket.Remove(p);
                    gatherReport = null;
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("Details")) { selected = p; batches = pair.Value; Switch(2); }
                ImGui.SameLine(); ImGui.TextUnformatted($"{pair.Value}× {p.Profession}  /  {catalog.Name(p.Id)}  ·  {p.Yield * pair.Value} units");
                ImGui.PopID();
            }
            ImGui.Separator();
            Section(FontAwesomeIcon.ShoppingBasket, "Still needed", "Inventory deducted");
            long? total = 0;
            var text = new StringBuilder();
            foreach (var part in ShoppingList.Missing(basket, owned).OrderBy(x => catalog.Name(x.Id)))
            {
                var price = prices.GetValueOrDefault(part.Id)?.Buy;
                long? cost = price > 0 ? price * part.Count : null;
                total += cost;
                var line = $"{part.Count}× {catalog.Name(part.Id)}";
                text.AppendLine(line);
                ImGui.TextUnformatted(line);
                ImGui.SameLine();
                Amount(cost.HasValue ? $"{Gil(cost)} gil" : "Unknown price", Gold);
            }
            if (copy) ImGui.SetClipboardText(text.ToString());
            Rule();
            if (text.Length == 0) ImGui.TextColored(Mint, "You already have all the ingredients.");
            ImGui.TextColored(total == null ? Amber : Mint, total == null ? "Some prices are missing. Total unavailable." : $"Remaining cost: {Gil(total)} gil");
        }
        ImGui.EndChild();
    }
}
