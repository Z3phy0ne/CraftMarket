using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using System.Numerics;
using System.IO;
using System.Text.Json;

namespace CraftMarket;

public sealed partial class Plugin
{
    string groupName = "My watchlist", schedule = "";
    int watchType, threshold = 10000, watchCount = 1, evening;
    static readonly string[] triggers = ["Purchase under limit", "Profit above limit", "Back in stock"];
    bool Quiet => ws.Quiet || ws.QuietCombat && condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat];
    void Monitor()
    {
        if (!Quiet && ws.Notices.Any(x => x.Pending))
        {
            chat.Print($"Craft & Market: {ws.Notices.Count(x => x.Pending)} alerts while quiet. See Workshop > Watchlists.");
            ws.Notices = ws.Notices.Select(x => x with { Pending = false }).ToList(); Touch();
        }
        if (scan != null || Environment.TickCount64 < nextWatch) return;
        nextWatch = Environment.TickCount64 + ws.Interval * 60000L;
        var active = ws.Watches.Where(w => w.World == world).ToArray();
        if (active.Length == 0) return;
        nextSnapshot = 0; Snapshot();
        var plans = active.Where(w => w.Plan != null).SelectMany(w => Resolve(w.Plan!).Keys).Distinct().ToDictionary(p => p, p => 1);
        var ids = active.Select(w => w.Id).Concat(Sourcing.Dependencies(plans.Keys, catalog.Recipes));
        FetchDetails(plans, [world], watch: true, only: ids);
    }
    void EvaluateWatches()
    {
        for (int i = 0; i < ws.Watches.Count; i++)
        {
            var w = ws.Watches[i];
            if (w.World != world || !books.TryGetValue(w.Id, out var b) || Market.Now - b.Checked > 120000 ||
                Market.Now - b.Upload > ws.InputHours * 3600000L) continue;
            long? value; bool hit, reset;
            if (w.Type == 1 && w.Plan != null)
            {
                var jobs = Resolve(w.Plan);
                if (jobs.Count == 0 || jobs.Count != w.Plan.Orders.Length || jobs.Keys.Any(p => !books.TryGetValue(p.Id, out var d) ||
                    d.Evidence(w.HQ, ws.SaleHours).Confidence == "Low" || Market.Now - d.Checked > 120000)) continue;
                var engine = Engine(Merge(w.Plan.Rules), true, w.Plan.Vendors, w.Plan.Gather);
                var input = engine.Prepare(jobs, Stock(engine));
                if (input.Lines.Keys.Where(x => x.Route is Route.Market or Route.Gather).Any(x =>
                    !books.TryGetValue(x.Id, out var d) || Market.Now - d.Checked > 120000 || Market.Now - d.Upload > ws.InputHours * 3600000L)) continue;
                value = Income(jobs, w.HQ) - input.Value;
                if (value == null) continue;
                hit = value >= w.Limit; reset = value < w.Limit * .95;
            }
            else
            {
                var q = b.Offers.Where(l => !w.HQ || l.HQ);
                value = Depth.Choose(q, w.Count, ws.BuyFee)?.Cash;
                hit = value <= w.Limit; reset = value == null || value > w.Limit * 1.05;
                if (w.Type == 0 && b.Evidence(w.HQ, ws.SaleHours).Confidence == "Low") continue;
            }
            if (reset && w.Fired) { ws.Watches[i] = w with { Fired = false }; Touch(); }
            if (!hit || w.Fired || Market.Now - w.Last < ws.Cooldown * 60000L) continue;
            string msg = $"{w.Name}: {catalog.Name(w.Id)}  /  {triggers[w.Type]} {Gil(w.Limit)} gil  /  now {Gil(value)}";
            if (!Quiet) chat.Print("Craft & Market: " + msg);
            ws.Watches[i] = w with { Fired = true, Last = Market.Now };
            ws.Notices.Add(new(Market.Now, msg, w, Quiet)); ws.Notices = ws.Notices.TakeLast(100).ToList(); Touch();
        }
    }
    void WatchPage()
    {
        Note("Optional alerts run while logged in on the selected market. Quiet alerts go to history. Sales evidence is required for price and profit triggers.");
        if (Toggle("Enable checks", ref ws.Alerts)) nextWatch = 0;
        ImGui.SameLine(); Toggle("Quiet", ref ws.Quiet); ImGui.SameLine(); Toggle("Quiet in combat", ref ws.QuietCombat);
        Num("Check every (min)", ref ws.Interval, 5, 1440); ImGui.SameLine(); Num("Cooldown (min)", ref ws.Cooldown, 1, 10080);
        TextBox("Group name", ref groupName);
        Select("Condition", ref watchType, triggers);
        if (target == 0) target = selected?.Id ?? 0;
        if (watchType != 1)
        {
            PickItem("Target", ref target, Inputs().Where(catalog.Tradable.Contains));
            Num("Units", ref watchCount, 1, 999999);
        }
        else Note("Uses the entire shopping list, or selected recipe when empty.");
        Num("Total threshold (gil)", ref threshold, 1);
        if (Btn("Add watch") && ws.Watches.Count < 50)
        {
            Project? project = null;
            if (watchType == 1)
            {
                var jobs = Work();
                if (jobs.Count == 0) return;
                target = jobs.First().Key.Id;
                project = Capture() with { Orders = jobs.Select(x => new Order(x.Key.RecipeId, x.Value, x.Key.Id)).ToArray(), Stock = [] };
            }
            if (target > 0 && !ws.Watches.Any(w => w.Id == target && w.Name == groupName && w.Type == watchType && w.World == world && w.Limit == threshold && w.HQ == hq && w.Count == watchCount))
            {
                ws.Watches.Add(new(groupName, world, target, hq, watchType, threshold, watchCount, project, watchType == 2));
                nextWatch = 0; Touch();
            }
        }
        if (Next("Check now") && ws.Alerts) nextWatch = 0;
        Note("Back in stock arms after a check below the requested quantity. Only watches for " + World(world) + " are checked.");
        if (ws.Watches.Count >= 50) Note("Maximum 50 watches. Remove a watch before adding more.");
        foreach (var group in ws.Watches.GroupBy(x => x.Name).ToArray())
        {
            Title(group.Key);
            foreach (var w in group)
            {
                Note($"{World(w.World)}   {catalog.Name(w.Id)} {(w.HQ ? "HQ" : "")}   {triggers[w.Type]} {Gil(w.Limit)}   {(w.Fired ? "Triggered" : "Waiting")}");
                if (Next("Remove##watch" + ws.Watches.IndexOf(w))) { ws.Watches.Remove(w); Touch(); return; }
            }
        }
        Title("Alert history");
        foreach (var n in ws.Notices.AsEnumerable().Reverse())
        {
            Note(Date(n.Time) + "   " + n.Text);
            if (Btn("Recheck & open##" + ws.Notices.IndexOf(n)) && scan == null)
            {
                var w = n.Watch;
                if (w.World != world) { SetWorld(w.World); status = "World changed. Click recheck again after loading."; return; }
                if (w.Plan != null) { Before(); Restore(w.Plan); FetchDetails(basket, [world]); Switch(3); }
                else
                {
                    hq = w.HQ; target = w.Id; FetchDetails(new(), [world], only: [target]);
                    if (catalog.Recipes.TryGetValue(target, out var variants)) { selected = variants[0]; batches = 1; Go(2); }
                    else { material = target; Go(4); }
                }
            }
        }
    }
    void Goals()
    {
        Num("Net profit goal", ref ws.Goal, 1); ImGui.SameLine(); Num("Days", ref ws.Horizon, 1, 7);
        Num("Total cash", ref ws.Capital); ImGui.SameLine(); Num("Keep in reserve", ref ws.Reserve);
        Num("Max % per item", ref ws.ProductPct, 1, 100); ImGui.SameLine(); Num("Unsold limit", ref ws.StockLimit, 1, 999999);
        if (Btn("Start period now")) { ws.GoalStart = Market.Now; schedule = ""; }
        var end = ws.GoalStart + ws.Horizon * 86400000L;
        Note($"{Date(ws.GoalStart)}  to  {Date(end)}");
        var profit = ws.Journal.Sum(x => x.ProfitSince(ws.GoalStart) - x.ProfitSince(end));
        ImGui.ProgressBar(Math.Clamp((float)profit / ws.Goal, 0, 1), new Vector2(-1, 1.5f * U), $"Realized {Gil(profit)} / {Gil(ws.Goal)}");
        var period = ws.Journal.Where(b => b.Start >= ws.GoalStart && b.Start < end).ToArray();
        Note($"Review   /   Expected {Gil(period.Sum(x => x.Expected - x.EstimatedCost))}   /   Active {period.Sum(b => (long)b.Seconds.Sum()) / 60} min   /   Unsold {period.Sum(b => (long)b.Left)} units");
        int today = (int)Math.Clamp((Market.Now - ws.GoalStart) / 86400000, 0, ws.Horizon);
        for (int i = 0; i < ws.Horizon; i++)
        {
            ImGui.PushID(i); Num($"Day {i + 1} minutes", ref ws.Evenings[i], 0, 1440);
            if (Next(i == evening ? "Editing jobs" : "Select jobs")) evening = i;
            if (i == evening)
            {
                for (int j = 0; j < 8; j++)
                {
                    if (j != 0) ImGui.SameLine();
                    bool yes = (ws.JobMasks[i] & (1 << j)) != 0;
                    if (Toggle(Catalog.Jobs[j], ref yes)) ws.JobMasks[i] ^= 1 << j;
                }
            }
            ImGui.PopID();
        }
        Note("Uses Today's shortlist and limits. Pending sales do not fund future purchases. Review stack prices again before buying.");
        if (Primary("Replan remaining days"))
        {
            Recommend();

            var cash = Math.Max(0, ws.Capital - ws.Reserve);
            var remaining = cash;
            long predicted = 0;
            var lines = new List<string>();
            var stock = Stock(Deep);
            var assigned = new HashSet<uint>();
            for (int i = today; i < ws.Horizon && profit + predicted < ws.Goal; i++)
            {
                int seconds = ws.Evenings[i] * 60;
                foreach (var e in tips.OrderByDescending(x => x.Profit / (double)x.Seconds))
                {
                    var p = e.Recipe;
                    if ((ws.JobMasks[i] & (1 << p.Job)) == 0 || assigned.Contains(p.Id)) continue;
                    var held = ws.Journal.Where(b => catalog.ByRecipe.GetValueOrDefault(b.Recipe)?.Id == p.Id).Sum(b => (long)b.Left);
                    int max = (int)Math.Min(100, Math.Min((ws.StockLimit - held) / p.Yield, seconds / Math.Max(1, PersonalTime(p))));
                    for (int n = max; n >= 1; n--)
                    {
                        var x = EstimateFor(p, n, Deep, stock);
                        if ((x.Issue != "" && x.Issue != "Time") || x.Seconds > seconds || x.Profit <= 0 || x.Input.Cash > remaining || x.Input.Cash > cash * (double)ws.ProductPct / 100) continue;
                        if (x.Input.Crafts.Keys.Any(r => (ws.JobMasks[i] & (1 << r.Job)) == 0)) continue;
                        foreach (var (id, count) in x.Input.Consumed) stock[id] -= count;
                        assigned.Add(p.Id); seconds -= x.Seconds; remaining -= (int)x.Input.Cash!.Value; predicted += x.Profit!.Value;
                        lines.Add($"Day {i + 1}  /  {catalog.Name(p.Id)} x{x.Units}   /   {x.Seconds / 60d:F1} min   /   spend {Gil(x.Input.Cash)}   /   profit {Gil(x.Profit)}"); break;
                    }
                    if (profit + predicted >= ws.Goal) break;
                }
            }
            var gap = Math.Max(0, ws.Goal - profit - predicted);
            var rate = tips.Select(e => e.Profit.GetValueOrDefault() * 60d / e.Seconds).DefaultIfEmpty().Max();
            schedule = $"Projected additional profit {Gil(predicted)}  /  Gap {Gil(gap)} gil  /  Cash left {Gil(remaining + ws.Reserve)}" +
                (gap > 0 && rate > 0 ? $"  /  At least {Math.Ceiling(gap / rate)} more minutes at best observed rate" : "") + "\n" + string.Join("\n", lines);
        }
        Note(schedule);
    }
}
