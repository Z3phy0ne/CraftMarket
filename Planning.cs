using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using System.Numerics;
using System.IO;
using System.Text.Json;

namespace CraftMarket;

public sealed partial class Plugin
{
    record Estimate(Plan Recipe, int Count, Supplies Input, long? Income, long? Profit, long? Low, int[] Time, string Issue, double Daily)
    {
        public int Seconds => Time.Sum();
        public int Units => Recipe.Yield * Count;
    }
    List<Estimate> tips = [];
    HashSet<uint> skipped = [];
    string reasons = "";
    int targetUnits = 1, gearIndex;
    bool global;
    uint material;
    static readonly string[] modes = ["Maximum profit", "Fast sales", "Lowest spend", "Personal gil / hour"];
    long? Income(Dictionary<Plan, int> jobs, bool quality)
    {
        long total = 0;
        foreach (var (p, n) in jobs)
        {
            var q = prices.GetValueOrDefault(p.Id);
            var sale = quality ? q?.Hq : q?.Nq;
            if (sale == null || sale.Estimate <= 0 || quality && !p.Hq) return null;
            var unit = sale.Estimate;
            if (quality && ws.HQChance < 100)
            {
                if (q!.Nq.Estimate == 0) return null;
                unit = (unit * ws.HQChance + q.Nq.Estimate * (100 - ws.HQChance)) / 100;
            }
            total += unit * p.Yield * n * (100 - fee) / 100;
        }
        return total;
    }
    string Issue(Plan p)
    {
        if (ws.OffJobs.Contains(p.Job)) return "Job disabled";
        if (levels[p.Job] < p.Level) return "Level too low";
        var g = ws.Gear[p.Job];
        if (p.Specialist && !g.Specialist) return "Specialist required";
        if (!HasBook(p)) return "Missing book: " + p.Book;
        if (p.Craftsmanship > g.Craft + ws.CraftBonus || p.Control > g.Control + ws.ControlBonus)
            return g.Craft == 0 || g.Control == 0 ? "Unknown gear" : "Gear below minimum";
        return "";
    }
    bool HasBook(Plan p)
    {
        if (p.Book == "" || ws.Books.Contains(p.Book)) return true;
        if (!catalog.BookIds.TryGetValue(p.RecipeId, out var id)) return false;
        if (!known.TryGetValue(id, out bool yes))
            known[id] = yes = unlock.IsSecretRecipeBookUnlocked(data.GetExcelSheet<Lumina.Excel.Sheets.SecretRecipeBook>().GetRow(id));
        return yes;
    }
    bool Passes(Plan p)
    {
        if (ws.Volatility > 0 && books.TryGetValue(p.Id, out var b) && b.Evidence(hq, ws.SaleHours).Spread > ws.Volatility) return false;
        if (!ws.Ready && !ws.Unknown) return true;
        var errors = Prepare(new() { { p, 1 } }).Crafts.Keys.Prepend(p).Select(Issue).Where(s => s != "").ToArray();
        return ws.Unknown ? errors.Contains("Unknown gear") : errors.Length == 0;
    }
    int PersonalTime(Plan p)
    {
        if (!ws.Personal) return ws.CraftSeconds;
        var times = ws.Journal.Where(b => b.Recipe == p.RecipeId && b.Seconds[3] > 0).Select(b => (long)b.Seconds[3] * p.Yield / b.Units).ToArray();
        return times.Length >= 3 ? (int)Math.Clamp(Depth.Median(times), 1, 3600) : ws.CraftSeconds;
    }
    Estimate EstimateFor(Plan p, int n, Sourcing engine, Dictionary<uint, int> stock)
    {
        Dictionary<Plan, int> jobs = new() { { p, n } };
        var s = engine.Prepare(jobs, stock);
        var issue = Issue(p);
        if (issue == "") foreach (var r in s.Crafts.Keys) if (Issue(r) != "") { issue = "Blocked subcraft"; break; }
        var q = prices.GetValueOrDefault(p.Id);
        var sale = hq ? q?.Hq : q?.Nq;
        var income = Income(jobs, hq);
        int[] time = [s.Cash>0?ws.ShopMinutes*60:0,
            (int)Math.Min(1000000000,s.Lines.Where(x=>x.Key.Route==Route.Gather).Sum(x=>(long)x.Value*ws.GatherSeconds)),
            s.Lines.Count>0?ws.TravelMinutes*60:0,
            (int)Math.Min(1000000000,(long)n*PersonalTime(p)+s.Crafts.Sum(x=>(long)x.Value*PersonalTime(x.Key)))];
        if (issue == "")
        {
            if (income == null || s.Value == null || s.Cash == null) issue = "Missing prices";
            else if (sale!.When < Market.Now - ws.SaleHours * 3600000L) issue = "Old sale";
            else if (s.Lines.Keys.Any(x => x.Route is Route.Market or Route.Gather &&
                (books.GetValueOrDefault(x.Id)?.Upload ?? prices.GetValueOrDefault(x.Id)?.Uploaded ?? 0) < Market.Now - ws.InputHours * 3600000L)) issue = "Old materials";
            else if (ws.LimitDemand && sale.Daily * ws.Days * ws.Share / 100 < n * p.Yield) issue = "Demand cap";
            else if (s.Cash > ws.Capital) issue = "Budget";
            else if (time.Sum() > ws.Minutes * 60) issue = "Time";
            else if (s.Waste > ws.Waste) issue = "Surplus limit";
            else if (income - s.Value < ws.TargetProfit) issue = "Profit target";
            else if (books.TryGetValue(p.Id, out var book) && book.Evidence(hq, ws.SaleHours).Confidence == "Low") issue = "Low confidence";
        }
        return new(p, n, s, income, income - s.Value, income * (100 - ws.Drop) / 100 - s.Value * (100 + ws.Rise) / 100, time, issue, sale?.Daily ?? 0);
    }
    void Recommend()
    {
        tips.Clear(); skipped.Clear();
        Dictionary<string, int> rejects = [];
        var stock = Stock(Deep);
        foreach (var p in Matching())
        {
            var q = prices.GetValueOrDefault(p.Id);
            if (q == null) continue;
            if (Issue(p) is { Length: > 0 } block) { rejects[block] = rejects.GetValueOrDefault(block) + 1; continue; }
            var e = EstimateFor(p, 1, books.ContainsKey(p.Id) ? Deep : Costs, stock);
            if (e.Issue != "") { rejects[e.Issue] = rejects.GetValueOrDefault(e.Issue) + 1; continue; }
            if (!Passes(p)) continue;
            tips.Add(e);
        }
        double Score(Estimate e) => ws.Mode switch { 1 => e.Daily, 2 => -e.Input.Cash!.Value, 3 => e.Profit!.Value * 3600d / e.Seconds, _ => e.Profit!.Value };
        tips = tips.OrderByDescending(e => ws.UseStock ? e.Input.Consumed.Values.Sum() : 0).ThenByDescending(Score)
            .DistinctBy(e => e.Recipe.Id).Take(60).Select(e => EstimateFor(e.Recipe, 1, Deep, stock))
            .Where(e => e.Issue == "").OrderByDescending(e => ws.UseStock ? e.Input.Consumed.Values.Sum() : 0).ThenByDescending(Score).ToList();
        reasons = string.Join("   /   ", rejects.OrderByDescending(x => x.Value).Take(5).Select(x => $"{x.Key}: {x.Value}"));
        if (tips.Count == 0) reasons += "  Scan prices, check Catalog filters and gear, or loosen limits.";
    }
    void Today()
    {
        Title("What should I craft today?");
        Note("One craft per suggestion. Uses current Catalog filters and market. Refresh recommendations after editing limits.");
        Num("Available gil", ref ws.Capital); ImGui.SameLine(); Num("Minutes", ref ws.Minutes, 1, 1440);
        Num("Minimum profit", ref ws.TargetProfit); ImGui.SameLine(); Num("Surplus gil limit", ref ws.Waste);
        Select("Priority", ref ws.Mode, modes); ImGui.SameLine(); Toggle("Use my stock first", ref ws.UseStock);
        if (ImGui.TreeNode("Time, jobs and sales limits"))
        {
            for (int i = 0; i < 8; i++)
            {
                if (i != 0) ImGui.SameLine();
                bool on = !ws.OffJobs.Contains(i);
                if (Toggle(Catalog.Jobs[i], ref on)) { if (on) ws.OffJobs.Remove(i); else ws.OffJobs.Add(i); }
            }
            Num("Seconds / craft", ref ws.CraftSeconds, 1, 3600); ImGui.SameLine(); Num("Seconds / gathered unit", ref ws.GatherSeconds, 1, 600);
            Num("Shopping min", ref ws.ShopMinutes, 0, 1440); ImGui.SameLine(); Num("Travel min", ref ws.TravelMinutes, 0, 1440);
            Toggle("Cap production by demand", ref ws.LimitDemand);
            Num("Share %", ref ws.Share, 1, 100); ImGui.SameLine(); Num("Days to sell", ref ws.Days, 1, 90);
            ImGui.TreePop();
        }
        if (Primary("Find my top three")) Recommend();
        if (Next("Check shortlisted stacks") && tips.Count > 0) FetchDetails(tips.Take(3).ToDictionary(x => x.Recipe, x => x.Count), [world], true);
        if (Next("Gear & books")) Go(3);
        Note("Estimates use unit prices until stacks are checked. Selling time is separate. " + reasons);
        if (tips.Count == 0 && reasons.Length > 0)
            Note("Try more time or gil, a lower profit target, older prices in Market details or a higher sales share.");
        foreach (var e in tips.Where(e => !skipped.Contains(e.Recipe.Id)).Take(3).ToArray())
        {
            var p = e.Recipe; ImGui.PushID((int)p.RecipeId);
            Title($"{catalog.Name(p.Id)}  x{e.Units}   /   {p.Profession} Lv. {p.Level}");
            Note($"Profit {Gil(e.Profit)} gil  /  Downside {Gil(e.Low)}  /  Spend {Gil(e.Input.Cash)}  /  {e.Daily:F2} sold per day");
            Note($"Fits in {Math.Ceiling(e.Seconds / 60d)} min. Buy {e.Time[0]}s, gather {e.Time[1]}s, travel {e.Time[2]}s, craft {e.Time[3]}s. Uses {e.Input.Consumed.Count} inventory items.");
            ImGui.TextColored(e.Low < 0 ? Amber : Soft, e.Low < 0 ? "Risk: price changes can erase the profit." : !books.ContainsKey(p.Id) ? "Risk: market depth has not been checked." : $"Risk: selling {e.Units} units may take {e.Units / Math.Max(.01, e.Daily):F1} days at full market demand.");
            if (Btn("Start this plan"))
            {
                var checkedNow = EstimateFor(p, e.Count, Deep, Stock(Deep));
                if (checkedNow.Issue != "") status = "Recalculate recommendations: " + checkedNow.Issue;
                else
                {
                    Before(); basket.Clear(); basket[p] = e.Count; selected = p; batches = e.Count;
                    var name = catalog.Name(p.Id) + " · " + Date(Market.Now);
                    if (!ws.Library.TryAdd(name, Capture())) ws.Library.TryAdd(name + " #" + Market.Now, Capture());
                    Switch(3);
                }
            }
            if (Next("Recipe")) { selected = p; batches = e.Count; Switch(2); }
            if (Next("Swap")) skipped.Add(p.Id);
            ImGui.PopID();
        }
    }
    void Readiness()
    {
        Select("Job", ref gearIndex, Catalog.Jobs);
        var g = ws.Gear[gearIndex];
        var name = g.Name; var craft = g.Craft; var control = g.Control; var cp = g.CP; var spec = g.Specialist;
        TextBox("Set name", ref name);
        Num("Craftsmanship", ref craft, 0, 99999); ImGui.SameLine(); Num("Control", ref control, 0, 99999);
        Num("CP", ref cp, 0, 9999); ImGui.SameLine(); Toggle("Specialist", ref spec);
        var update = new Gear(name, craft, control, cp, spec, g.Time);
        if (update != g) { ws.Gear[gearIndex] = update; Changed(); }
        if (Btn("Read equipped job"))
        {
            var j = (int)player.ClassJob.RowId - 8;
            if (j is >= 0 and < 8)
            {
                gearIndex = j;
                ws.Gear[j] = ws.Gear[j] with
                {
                    Craft = (int)player.GetAttribute(Dalamud.Game.Player.PlayerAttribute.Craftsmanship),
                    Control = (int)player.GetAttribute(Dalamud.Game.Player.PlayerAttribute.Control),
                    CP = (int)player.GetAttribute(Dalamud.Game.Player.PlayerAttribute.CraftingPoints),
                    Time = Market.Now
                };
                Changed();
            }
            else status = "Equip a crafting job first.";
        }
        if (Next("Save set")) ws.Sets[gearIndex + " " + name] = ws.Gear[gearIndex];
        foreach (var pair in ws.Sets.Where(x => x.Key.StartsWith(gearIndex + " ")))
            if (Btn("Wear in preview: " + pair.Key)) { ws.Gear[gearIndex] = pair.Value; Changed(); }
        Note("Last import: " + Date(g.Time) + ". Equipped stats can include buffs. Check specialist status manually.");
        if (Num("Craft bonus", ref ws.CraftBonus, 0, 9999) | Num("Control bonus", ref ws.ControlBonus, 0, 9999)) Changed();
        Num("Expected HQ %", ref ws.HQChance, 0, 100);
        if (Toggle("Ready only in Opportunities", ref ws.Ready)) { ws.Unknown = false; dirty = true; }
        if (Toggle("Unknown gear only", ref ws.Unknown)) { ws.Ready = false; dirty = true; }
        if (Btn("Recheck book unlocks")) { known.Clear(); Changed(); }
        Title("Recipe checks   /   minimum requirements only");
        var jobs = Work(); var parts = Prepare(jobs);
        foreach (var p in jobs.Keys.Concat(parts.Crafts.Keys).Concat(Focus().Keys).Distinct())
        {
            var reason = Issue(p); Note($"{p.Profession} {catalog.Name(p.Id)}  /  {(reason == "" ? "Meets known requirements" : reason)}");
            if (reason != "" && parts.Crafts.ContainsKey(p) && Btn("Buy instead##" + p.RecipeId)) { ws.Local[p.Id] = new(Route.Market); Changed(); }
        }
        Title("Book checklist   /   active and saved recipes");
        var all = ws.Library.Values.SelectMany(x => Resolve(x).Keys).Concat(jobs.Keys).Concat(parts.Crafts.Keys).Concat(Focus().Keys).Distinct();
        foreach (var group in all.Where(x => x.Book != "").GroupBy(x => x.Book).OrderByDescending(x => x.Count()))
        {
            Note($"{group.Key}   /   {group.Count()} recipes   /   {(HasBook(group.First()) ? "Unlocked" : "Missing")}");
            if (Flag("Manual confirmation##" + group.Key, ws.Books, group.Key)) Changed();
        }
    }
    void Batching()
    {
        if (selected is not { } p) { Note("Select a recipe first."); return; }
        Num("Target units", ref targetUnits, 1, 999 * p.Yield);
        if (Next("Set crafts")) batches = Math.Clamp((targetUnits + p.Yield - 1) / p.Yield, 1, 999);
        Num("Crafts", ref batches, 1, 999); ImGui.SameLine(); Num("Budget", ref ws.Capital);
        var stock = Stock(Deep);
        var e = EstimateFor(p, batches, Deep, stock);
        Note($"Output {e.Units}   /   Extra {Math.Max(0, e.Units - targetUnits)}   /   Checked stacks {e.Input.Picks.Count}   /   Demand cap {Math.Floor(e.Daily * ws.Share * ws.Days / 100)} units");
        if (Btn("Refresh stacks")) FetchDetails(Focus(), [world]);
        if (Next("Largest fit (up to 100 crafts)"))
        {
            var fit = Enumerable.Range(1, 100).Reverse().FirstOrDefault(n => EstimateFor(p, n, Deep, stock).Issue == "");
            if (fit != 0) batches = fit; else status = "No size fits Today limits.";
        }
        if (Next("Add to shopping list")) { Before(); basket[p] = Math.Min(999, basket.GetValueOrDefault(p) + batches); }
        var next = EstimateFor(p, batches + 1, Deep, stock);
        Note($"Next craft costs {Gil(next.Input.Cash - e.Input.Cash)} more gil. {e.Issue}");
        Title("Size comparison   /   relative cash needed");
        var tests = new[] { 1, 2, 5, 10, 20, 50, batches }.Distinct().Order().Select(n => EstimateFor(p, n, Deep, stock)).ToArray();
        var max = Math.Max(1, tests.Max(x => x.Input.Cash) ?? 1);
        foreach (var item in tests)
        {
            ImGui.ProgressBar((float)(item.Input.Cash ?? 0) / max, new Vector2(-1, 1.25f * U),
                $"{item.Count} crafts  /  Spend {Gil(item.Input.Cash)}  /  Profit {Gil(item.Profit)}  /  Surplus {Gil(item.Input.Waste)}  {item.Issue}");
        }
        foreach (var pair in e.Input.Extra) Note($"Left over: {catalog.Name(pair.Key)} x{pair.Value}");
    }
}
