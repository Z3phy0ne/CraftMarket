using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using System.Numerics;
using System.IO;
using System.Text.Json;

namespace CraftMarket;

public sealed partial class Plugin
{
    uint addWorld;
    record Stop(string Zone, uint Id, int Count, Vendor? Shop, string Label, uint Territory);
    readonly Dictionary<(uint, uint), long> previous = [];
    void Worlds()
    {
        uint home = player.HomeWorld.RowId;
        if (world != home)
        {
            Note("Anchor sales on your home world before comparing shopping destinations.");
            if (Btn("Use " + World(home)) && scan == null) SetWorld(home);
            return;
        }
        var jobs = Work();
        if (jobs.Count == 0) { Note("Choose a recipe or create a shopping list."); return; }
        var s = Prepare(jobs);
        var needed = s.Lines.Where(x => x.Key.Route == Route.Market).ToDictionary(x => x.Key.Id, x =>
            x.Value - (s.Picks.ContainsKey(x.Key.Id) ? s.Extra.GetValueOrDefault(x.Key.Id) : 0));
        Note("Home sales: " + World(home) + ". Compares market rows only. Enter extra purchases not yet in inventory. Clear them once your bags update.");
        ImGui.SetNextItemWidth(12 * U);
        if (ImGui.BeginCombo("Visit list", World(addWorld)))
        {
            foreach (var pair in catalog.Worlds.OrderBy(x => x.Value))
                if (pair.Key != home && ImGui.Selectable(pair.Value, pair.Key == addWorld)) addWorld = pair.Key;
            ImGui.EndCombo();
        }
        if (Next("Add world") && addWorld != 0 && ws.Worlds.Count < 10) ws.Worlds.Add(addWorld);
        Num("Visit limit", ref ws.Visits, 0, 10); ImGui.SameLine(); Num("Minimum saving / visit", ref ws.Saving);
        Num("Gil / visit", ref ws.TravelCost); ImGui.SameLine(); Num("Minutes / visit", ref ws.VisitMinutes, 0, 600);
        var worlds = ws.Worlds.Prepend(home).Except(ws.SkippedWorlds).Distinct().ToArray();
        if (Btn("Compare all")) FetchDetails(jobs, worlds, only: needed.Keys);
        uint current = player.CurrentWorld.RowId;
        if (Next("Arrival check: " + World(current)))
        {
            foreach (var id in needed.Keys)
                if (away.TryGetValue((current, id), out var d)) previous[(current, id)] = Depth.Choose(d.Offers, needed[id], ws.BuyFee)?.Cash ?? 0;
            FetchDetails(jobs, [current], only: needed.Keys);
        }
        if (Next("Reset acquired")) ws.Acquired.Clear();
        foreach (var id in ws.Worlds.ToArray())
        {
            ImGui.PushID((int)id);
            if (Btn(ws.SkippedWorlds.Contains(id) ? "Restore" : "Skip"))
            { if (!ws.SkippedWorlds.Remove(id)) ws.SkippedWorlds.Add(id); }
            if (Next("Remove")) ws.Worlds.Remove(id);
            ImGui.SameLine(); Note(World(id)); ImGui.PopID();
        }
        foreach (var id in needed.Keys.ToArray())
        {
            int n = ws.Acquired.GetValueOrDefault(id);
            if (Num(catalog.Name(id) + " acquired##" + id, ref n, 0, needed[id])) ws.Acquired[id] = n;
            needed[id] = Math.Max(0, needed[id] - n); if (needed[id] == 0) needed.Remove(id);
        }
        if (needed.Count == 0) { Note("No remaining market purchases."); return; }
        var stamp = string.Join(",", worlds) + ":" + string.Join(",", needed.OrderBy(x => x.Key)) + $":{ws.Visits}/{ws.TravelCost}/{ws.VisitMinutes}/{ws.Saving}";
        if (stamp != routeStamp) { routeResult = ""; routeStamp = stamp; }
        if (!Btn("Calculate best route") && routeResult != "") { Note(routeResult); return; }
        var lines = new List<string>();
        var byWorld = new Dictionary<uint, Dictionary<uint, Pick>>();
        foreach (var w in worlds)
        {
            var picks = byWorld[w] = [];
            foreach (var (id, count) in needed)
            {
                var key = (w, id);
                var b = away.GetValueOrDefault(key);
                var pick = b == null ? null : Depth.Choose(b.Offers.Where(l => !Deep.RuleFor(id).Hq || l.HQ), count, ws.BuyFee);
                if (pick != null) picks[id] = pick;
                lines.Add($"{World(w)}   {catalog.Name(id)} x{count}: {(b == null ? "Not loaded" : pick == null ? "Insufficient supply" : Gil(pick.Cash) + " gil")}  {Age(b?.Upload ?? 0)} {(previous.TryGetValue(key, out var old) && old != pick?.Cash ? "Changed" : "")}");
            }
            lines.Add($"{World(w)} basket: {(picks.Count == needed.Count ? Gil(picks.Values.Sum(x => x.Cash) + (w == home ? 0 : ws.TravelCost)) : "Incomplete")}");
        }
        long best = long.MaxValue; string route = "No full basket. Check missing items."; long chosenCost = long.MaxValue; long single = long.MaxValue; string one = "-";
        var remote = worlds.Where(x => x != home).ToList();
        for (int mask = 0; mask < 1 << remote.Count; mask++)
        {
            var allowed = remote.Where((_, i) => (mask & (1 << i)) != 0).Prepend(home).ToList();
            if (allowed.Count > ws.Visits + 1) continue;
            var chosen = needed.Keys.Select(i => (Item: i, Pick: allowed.Where(w => byWorld[w].ContainsKey(i)).Select(w => (W: w, P: byWorld[w][i])).MinBy(x => x.P.Cash))).ToArray();
            if (chosen.Any(x => x.Pick.P == null)) continue;
            int visits = chosen.Select(x => x.Pick.W).Distinct().Count(x => x != home);
            long total = chosen.Sum(x => x.Pick.P.Cash) + (long)visits * ws.TravelCost;
            long score = total + (long)visits * ws.Saving;
            if (score < best)
            {
                best = score; chosenCost = total;
                route = $"Suggested: {Gil(total)} gil incl. visits / {visits * ws.VisitMinutes} min travel\n" +
                    string.Join("\n", chosen.Select(x => $"{World(x.Pick.W)}  {catalog.Name(x.Item)}   {string.Join(" + ", x.Pick.P.Lots.Select(l => $"{l.Quantity} x {l.Unit}"))}"));
            }
        }
        foreach (var pair in byWorld.Where(x => x.Value.Count == needed.Count && (x.Key == home || ws.Visits > 0)))
        {
            long cost = pair.Value.Values.Sum(p => p.Cash) + (pair.Key == home ? 0 : ws.TravelCost);
            if (cost < single) { single = cost; one = World(pair.Key) + " " + Gil(cost) + " gil"; }
        }
        routeResult = "Best single world: " + one + (single == long.MaxValue ? "" : $"  /  Extra savings {Gil(Math.Max(0, single - chosenCost))} gil") + "\n" + route + "\n\n" + string.Join("\n", lines);
        Note(routeResult);
    }
    string routeResult = "", routeStamp = "";
    string Windows(Stop s)
    {
        if (!catalog.Windows.TryGetValue((s.Id, s.Label), out var times)) return "";
        int now = (int)(Market.Now / 1000 * 12 / 35 % 1440);
        var t = times.MinBy(t => (now - t.Start + 1440) % 1440 < t.Duration ? 0 : (t.Start - now + 1440) % 1440);
        var active = (now - t.Start + 1440) % 1440 < t.Duration;
        return $"  /  {(active ? "Open" : "Next")} ET {t.Start / 60:D2}:{t.Start % 60:D2} for {t.Duration} min";
    }
    void Trip()
    {
        var s = Prepare(Work());
        var vendors = s.Lines.Where(x => x.Key.Route == Route.Vendor).Select(x => x.Key.Id).ToHashSet();
        List<Stop> stops = [];
        int Fare(string zone, uint territory)
        {
            if (ws.Fares.TryGetValue(zone, out var custom)) return custom;
            return teleports.Where(t => t.TerritoryId == territory).Select(t => (int)t.GilCost).DefaultIfEmpty(-1).Min();
        }
        var all = vendors.SelectMany(id => catalog.Vendors.Offers[id].Where(v => Allowed(v) && !ws.Skipped.Contains(v.Place!.Zone))
            .Select(v => (Id: id, V: v))).ToArray();
        while (vendors.Count > 0)
        {
            var bundle = all.Where(x => vendors.Contains(x.Id)).GroupBy(x => (x.V.Name, x.V.Place)).OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key.Place!.Zone == ws.First ? 0 : 1).FirstOrDefault();
            if (bundle == null) break;
            foreach (var (id, v) in bundle)
            {
                stops.Add(new(v.Place!.Zone, id, s.Lines[(Route.Vendor, id)], v, v.Name, v.Place.Territory));
                vendors.Remove(id);
            }
        }
        foreach (var id in vendors) Note("No remaining vendor stop: " + catalog.Name(id));
        foreach (var (key, count) in s.Lines.Where(x => x.Key.Route == Route.Gather))
        {
            var choices = (catalog.Sources.GetValueOrDefault(key.Id) ?? []).Where(x => x.StartsWith("MIN ") || x.StartsWith("BTN "))
                .Select(label => (Zone: label.Split(" · ").Last(), Label: label)).Where(x => !ws.Skipped.Contains(x.Zone))
                .OrderBy(x => x.Zone == ws.First ? 0 : stops.Any(s => s.Zone == x.Zone) ? 1 : 2).ToArray();
            if (choices.Length == 0) { Note("Check gathering location: " + catalog.Name(key.Id)); continue; }
            var c = choices[0]; stops.Add(new(c.Zone, key.Id, count, null, c.Label, catalog.Territories.GetValueOrDefault(c.Zone)));
        }
        Note("Grouped by shared vendors and zones. Fares are from your current location. Check destination access and adjust costs before leaving.");
        TextBox("Start zone", ref ws.First); ImGui.SameLine(); TextBox("End zone", ref ws.Last);
        if (Btn("Reset trip")) { ws.Skipped.Clear(); ws.Visited.Clear(); ws.Fares.Clear(); ws.First = ws.Last = ""; }
        foreach (var zone in ws.Skipped.ToArray()) if (Next("Restore " + zone)) ws.Skipped.Remove(zone);
        bool first = true;
        foreach (var group in stops.GroupBy(x => x.Zone).OrderBy(g => ws.Visited.Contains(g.Key) ? 3 : g.Key == ws.First ? 0 : g.Key == ws.Last ? 2 : 1)
            .ThenBy(g => Fare(g.Key, g.First().Territory)))
        {
            var z = group.Key; ImGui.PushID(z);
            Title((first && !ws.Visited.Contains(z) ? "Next stop   /   " : "") + z);
            first = false;
            if (Btn("Start here")) ws.First = z;
            if (Next("End here")) ws.Last = z;
            if (Next("Skip & reroute")) ws.Skipped.Add(z);
            ImGui.SameLine(); Flag("Visited", ws.Visited, z);
            int f = Fare(z, group.First().Territory);
            if (Num("Fare (-1 unknown)", ref f, -1, 999999)) ws.Fares[z] = f;
            long? savings = 0;
            Dictionary<uint, int> gather = [];
            foreach (var stop in group.OrderBy(t => t.Label))
            {
                Note($"{stop.Label}  /  {catalog.Name(stop.Id)} x{stop.Count}" + Windows(stop));
                if (stop.Shop?.Place is { } place)
                {
                    if (Next("Map##" + stop.Id)) gameGui.OpenMapWithMapLink(place.Territory, place.Map, place.Position);
                    var unit = Deep.Unit(stop.Id); savings += unit == 0 ? null : (unit - stop.Shop.Price) * stop.Count;
                }
                else gather[stop.Id] = owned.GetValueOrDefault(stop.Id) + stop.Count;
            }
            if (group.Any(x => x.Shop != null))
            {
                Note($"Vendor savings after fare: {Gil(f < 0 ? null : savings - f)} gil vs market unit prices.");
                if (f >= 0 && savings < f && gather.Count == 0)
                {
                    ImGui.TextColored(Amber, "This trip costs more than it saves at current unit prices.");
                    if (Btn("Buy these on the market instead"))
                    {
                        Before();
                        foreach (var stop in group) ws.Local[stop.Id] = Deep.RuleFor(stop.Id) with { Source = Route.Market, Recipe = 0 };
                        Changed();
                    }
                }
            }
            if (gather.Values.Any(v => v > 999999)) Note("Reduce the plan before exporting.");
            else if (gather.Count > 0 && Btn("Copy zone to GatherBuddy")) ImGui.SetClipboardText(new GatherPlan(gather, []).ToClipboardText("C&M - " + z)!);
            ImGui.PopID();
        }
    }
}
