using Dalamud.Bindings.ImGui;
using Dalamud.Utility;
using System.Numerics;
using System.Text;
using GameMap = Lumina.Excel.Sheets.Map;

namespace CraftMarket;

public sealed partial class Plugin
{
    void SourcingBar()
    {
        bool changed = Toggle("Prefer NPC vendors", ref useVendors);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Compare regular gil shops with the market and crafting. NPCs win ties. Turn off to exclude vendors.");
        ImGui.SameLine();
        changed |= Toggle("Gather materials", ref gatherMaterials);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Gather eligible raw materials instead of buying them on the market. Profit uses their market value.");
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Soft, "Profit includes the value of gathered materials.");
        if (changed)
        {
            Changed();
            dirty = true; page = 0; scrollTop = true;
        }
    }

    static string SourceName(Route route) => route switch
    {
        Route.Vendor => "NPC vendors",
        Route.Market => "Market Board",
        Route.Gather => "Gathering",
        Route.Craft => "Crafting",
        _ => "Other sources"
    };

    void VendorsFor(uint id)
    {
        if (!catalog.Vendors.Offers.TryGetValue(id, out var vendors) || vendors.Count == 0) return;
        ImGui.PushID((int)id);
        if (ImGui.SmallButton($"Vendors ({vendors.Count})")) ImGui.OpenPopup("vendors");
        ImGui.SetNextWindowSizeConstraints(new Vector2(30 * U, 0), new Vector2(54 * U, 24 * U));
        if (ImGui.BeginPopup("vendors"))
        {
            ImGui.TextColored(Gold, $"{catalog.Name(id)}   ·   {vendors[0].Price:N0} gil each");
            ImGui.TextColored(Soft, "Check shop access before traveling. Travel costs are excluded.");
            ImGui.Separator();
            int i = 0;
            foreach (var vendor in vendors.Where(x => !ws.Exclude.Contains(x.Name) && !ws.Exclude.Contains(x.Place?.Zone ?? "")))
            {
                ImGui.PushID(i++);
                if (vendor.Place is { } place && data.GetExcelSheet<GameMap>().TryGetRow(place.Map, out var map))
                {
                    var coords = MapUtil.WorldToMap(new Vector2(place.Position.X, place.Position.Z), map);
                    if (ImGui.SmallButton("Map"))
                    {
                        if (gameGui.OpenMapWithMapLink(place.Territory, place.Map, place.Position)) ImGui.CloseCurrentPopup();
                        else status = "The game could not open this map.";
                    }
                    ImGui.SameLine();
                    ImGui.TextUnformatted($"{vendor.Name}  ·  {place.Zone}  (X {MathF.Floor(coords.X * 10) / 10:F1}, Y {MathF.Floor(coords.Y * 10) / 10:F1})");
                }
                else ImGui.TextColored(Soft, $"{vendor.Name}  ·  Location unavailable");
                if (vendor.Restricted) { ImGui.SameLine(); ImGui.TextColored(Amber, "Conditional"); }
                ImGui.PopID();
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    void SupplyRows(Supplies plan, bool copy)
    {
        var text = new StringBuilder();
        ImGui.TextColored(plan.Cash == null ? Amber : Mint, plan.Cash == null ? "Purchase total unavailable" : $"To spend: {Gil(plan.Cash)} gil");
        ImGui.SameLine();
        ImGui.TextColored(Soft, "After inventory · excludes travel and gathering time");
        Note($"Stack checks: {plan.Picks.Count} inputs   /   Other market costs use unit estimates. Surplus value {Gil(plan.Waste)} gil.");
        foreach (var (id, option) in plan.Picks)
            Note($"{catalog.Name(id)}   {string.Join(" + ", option.Lots.Select(l => $"{l.Quantity} x {l.Unit}"))}  {(option.Limited ? "Best found" : "")}");
        foreach (var route in new[] { Route.Vendor, Route.Market, Route.Craft, Route.Gather, Route.Unknown })
        {
            var lines = plan.Lines.Where(x => x.Key.Route == route).OrderBy(x => catalog.Name(x.Key.Id)).ToList();
            if (route == Route.Craft ? plan.Crafts.Count == 0 : lines.Count == 0) continue;
            ImGui.Separator();
            ImGui.TextColored(Cyan, SourceName(route));
            text.AppendLine(SourceName(route));
            if (route == Route.Craft)
            {
                foreach (var (sub, times) in plan.Crafts)
                {
                    var label = $"{times}× {sub.Profession}  ·  {catalog.Name(sub.Id)}  ({times * sub.Yield} units)";
                    ImGui.TextUnformatted(label);
                    text.AppendLine(label);
                }
            }
            foreach (var (key, count) in lines)
            {
                var id = key.Id;
                var label = $"{count:N0}× {catalog.Name(id)}";
                ImGui.TextUnformatted(label);
                text.AppendLine(label);
                if (route == Route.Vendor)
                {
                    ImGui.SameLine();
                    VendorsFor(id);
                    ImGui.SameLine();
                    Amount($"{Gil((long)count * catalog.Vendors.Prices[id])} gil", Gold);
                }
                else if (route == Route.Market)
                {
                    ImGui.SameLine();
                    Amount($"{Gil(plan.Picks.TryGetValue(id, out var pick) ? pick.Lots.Sum(x => x.Price(ws.BuyFee)) : count * Deep.Unit(id))} gil", Gold);
                }
                else if (route == Route.Gather && catalog.Sources.TryGetValue(id, out var sources))
                {
                    var location = sources.FirstOrDefault(x => x.StartsWith("MIN ") || x.StartsWith("BTN "));
                    if (location != null) { ImGui.SameLine(); ImGui.TextColored(Soft, location); }
                }
            }
        }
        if (text.Length == 0) ImGui.TextColored(Mint, "You already have all the ingredients.");
        else if (copy) ImGui.SetClipboardText(text.ToString());
    }
}
