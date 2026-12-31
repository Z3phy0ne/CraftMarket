using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using System.Numerics;
using System.IO;
using System.Text.Json;

namespace CraftMarket;

public sealed partial class Plugin
{
    int logIndex, timer = -1;
    long timerStart;
    int tradeQty = 1, tradePrice, tradeFee, tradeAge, unitPrice, units = 1, purchaseFee;
    string purchase = "Materials";
    bool tradeHQ;
    string Backup => Path.Combine(pi.ConfigDirectory.FullName, $"ledger-{character}.json");
    void BuildQueue()
    {
        var orders = Work();
        var all = new Dictionary<Plan, int>(Prepare(orders).Crafts);
        foreach (var pair in orders) all[pair.Key] = all.GetValueOrDefault(pair.Key) + pair.Value;
        var list = new List<Step>();
        int last = -1;
        while (all.Count > 0)
        {
            var pending = all.Keys.Select(p => p.Id).ToHashSet();
            var job = all.Keys.Where(r => !r.Parts.Any(x => pending.Contains(x.Id))).OrderByDescending(x => x.Job == last).ThenBy(x => x.Job).FirstOrDefault();
            if (job == null) { status = "Recipe cycle. Check source locks."; return; }
            list.Add(new(job.RecipeId, all[job], 0, owned.GetValueOrDefault(job.Id)));
            last = job.Job; all.Remove(job);
        }
        ws.Queue = list; ws.Paused = false; Touch();
    }
    unsafe void OpenRecipe(Plan recipe)
    {
        if (!player.IsLoaded || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat] ||
           condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Crafting]) { status = "Finish your current action first."; return; }
        var agent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentRecipeNote.Instance();
        if (agent != null) agent->OpenRecipeByRecipeId(recipe.RecipeId);
    }
    void QueuePage()
    {
        Note("Build from Shopping list or the selected recipe. Rebuilding replaces progress. Confirm completed crafts manually.");
        if (Primary(ws.Queue.Count == 0 ? "Build queue" : "Rebuild from list") && Work().Count != 0) BuildQueue();
        if (Next(ws.Paused ? "Resume" : "Pause")) ws.Paused = !ws.Paused;
        var remaining = ws.Queue.Where(s => s.Count > s.Done && catalog.ByRecipe.ContainsKey(s.Recipe)).ToArray();
        if (remaining.Length > 0 && Next("Copy remaining to Artisan"))
        {
            ImGui.SetClipboardText(Step.Artisan(remaining));
            status = "Copied JSON. In Artisan use Import list from clipboard. Check recipe counts before starting.";
        }
        if (remaining.Length > 0)
        {
            var step = remaining[0]; var next = catalog.ByRecipe[step.Recipe];
            Title((ws.Paused ? "Paused" : "Next") + "   /   " + next.Profession + "   /   " + catalog.Name(next.Id) + " x" + (step.Count - step.Done));
            if (Btn("Open Crafting Log")) OpenRecipe(next);
            if (Next("Show recipe")) { selected = next; batches = Math.Min(999, step.Count - step.Done); Switch(2); }
            if (Next("Recheck missing materials")) ImGui.OpenPopup("recovery");
            if (ImGui.BeginPopup("recovery"))
            {
                var supplies = Prepare(new() { { next, step.Count - step.Done } });
                SupplyRows(supplies, false);
                if (Btn("Rebuild remaining work after failure"))
                {
                    var jobs = remaining.Where(x => basket.Keys.Any(p => p.RecipeId == x.Recipe)).ToArray();
                    if (jobs.Length > 0)
                    {
                        Before(); basket.Clear();
                        foreach (var stepLeft in jobs) basket[catalog.ByRecipe[stepLeft.Recipe]] = Math.Min(999, stepLeft.Count - stepLeft.Done);
                        BuildQueue();
                    }
                    else status = "Rebuild from the selected recipe or shopping list.";
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            foreach (var part in next.Parts) Note($"{catalog.Name(part.Id)}   {owned.GetValueOrDefault(part.Id)} / {part.Count * (step.Count - step.Done)}");
        }
        Title("Production order   /   review before exporting");
        for (int i = 0; i < ws.Queue.Count; i++)
        {
            var step = ws.Queue[i]; ImGui.PushID(i);
            if (catalog.ByRecipe.TryGetValue(step.Recipe, out var p))
            {
                ImGui.TextColored(step.Count == step.Done ? Mint : Paper, $"{i + 1}. {p.Profession}   {catalog.Name(p.Id)}  /  {step.Count} crafts");
                ImGui.BeginDisabled(ws.Paused);
                int done = step.Done;
                Num("Done", ref done, 0, step.Count);
                int actual = Math.Clamp((owned.GetValueOrDefault(p.Id) - step.Initial) / p.Yield, 0, step.Count);
                if (Next("Use inventory delta: " + actual)) done = actual;
                if (Next("+1")) done = Math.Min(step.Count, done + 1);
                int h = Math.Min(step.HQ, done * p.Yield), keep = Math.Min(step.Keep, done * p.Yield);
                if (done > 0)
                {
                    Num("HQ units", ref h, 0, done * p.Yield); ImGui.SameLine();
                    Num("Keep for crafts", ref keep, 0, done * p.Yield);
                    Note($"NQ {done * p.Yield - h}  /  HQ {h}  /  Sellable {done * p.Yield - keep}");
                }
                ws.Queue[i] = step with { Done = done, HQ = h, Keep = keep };
                ImGui.EndDisabled();
            }
            else Note("Missing recipe. Rebuild the queue.");
            ImGui.PopID();
        }
    }
    void StopTimer()
    {
        if (timer >= 0 && logIndex < ws.Journal.Count)
        {
            var b = ws.Journal[logIndex];
            b.Seconds[timer] = (int)Math.Min(10000000, b.Seconds[timer] + (Environment.TickCount64 - timerStart) / 1000);
            Touch();
        }
        timer = -1;
    }
    void CreateReceipt(Plan recipe)
    {
        StopTimer();
        var e = EstimateFor(recipe, batches, Deep, Stock(Deep));
        var b = new Batch
        {
            Recipe = recipe.RecipeId,
            Units = e.Units,
            HqUnits = hq ? e.Units : 0,
            EstimatedCost = e.Input.Value ?? 0,
            EstimatedCash = e.Input.Cash ?? 0,
            Surplus = e.Input.Waste,
            NQPrice = prices.GetValueOrDefault(recipe.Id)?.Nq.Estimate ?? 0,
            HQPrice = prices.GetValueOrDefault(recipe.Id)?.Hq.Estimate ?? 0,
            Expected = e.Income ?? 0,
            PlannedSeconds = e.Seconds,
            Forecast = e.Time,
            SellFee = fee,
            NonCash = Math.Max(0, (e.Input.Value ?? 0) - (e.Input.Cash ?? 0) + e.Input.Waste)
        };
        for (long amount = e.Input.Cash ?? 0; amount > 0 && b.Purchases.Count < 5000; amount -= 999999999)
            b.Purchases.Add(new("Estimated spend (replace with actual)", 1, (int)Math.Min(999999999, amount), 0));
        ws.Journal.Add(b); logIndex = ws.Journal.Count - 1; Touch();
    }
    bool PickBatch()
    {
        if (ws.Journal.Count == 0) { Note("Start a batch from Sales journal."); return false; }
        logIndex = Math.Clamp(logIndex, 0, ws.Journal.Count - 1);
        var index = logIndex;
        if (Select("Batch", ref index, ws.Journal.Select((b, i) => $"#{i + 1} {catalog.Name(catalog.ByRecipe.GetValueOrDefault(b.Recipe)?.Id ?? 0)} x{b.Units}").ToArray()))
        { StopTimer(); logIndex = index; }
        return true;
    }
    void Journal()
    {
        if (Btn("Start selected batch")) { if (selected != null) CreateReceipt(selected); else status = "Select a recipe first."; }
        if (Next("Backup ledger"))
        {
            WorkshopState.Save(Backup, JsonSerializer.Serialize(ws.Journal, WorkshopState.Json));
            status = "Ledger backup saved locally.";
        }
        if (Next("Merge backup"))
        {
            try
            {
                var imported = JsonSerializer.Deserialize<List<Batch>>(File.ReadAllText(Backup), WorkshopState.Json)!;
                if (!imported.All(b => b.Valid())) throw new InvalidDataException();
                var seen = ws.Journal.Select(b => b.Id).ToHashSet();
                int before = ws.Journal.Count; ws.Journal.AddRange(imported.Where(x => seen.Add(x.Id)));
                status = $"Restored {ws.Journal.Count - before} batches. Existing IDs kept."; Touch();
            }
            catch { status = "Invalid or missing backup."; }
        }
        if (!PickBatch()) return;
        var b = ws.Journal[logIndex];
        Note($"Started {Date(b.Start)}  /  planned net sales {Gil(b.Expected)}  /  planned cost {Gil(b.EstimatedCost)}. Missing estimates start at zero.");
        Note("Replace estimated spending with actual costs. Only record costs attributable to this batch.");
        Title("Purchases");
        for (int i = 0; i < b.Purchases.Count; i++)
        {
            var x = b.Purchases[i];
            Note($"{x.Item} x{x.Qty} at {Gil(x.Unit)} + {x.Fee} fee = {Gil(x.Total)}");
            if (Next("Correct##buy" + i)) { purchase = x.Item; units = x.Qty; unitPrice = x.Unit; purchaseFee = x.Fee; b.Purchases.RemoveAt(i); break; }
        }
        TextBox("Input", ref purchase); ImGui.SameLine(); Num("Quantity", ref units, 1, 999999);
        Num("Unit price", ref unitPrice); ImGui.SameLine(); Num("Buy fees", ref purchaseFee);
        if (Next("Record cost") && b.Purchases.Count < 5000) { b.Purchases.Add(new(purchase, units, unitPrice, purchaseFee)); purchaseFee = unitPrice = 0; units = 1; }
        int non = (int)Math.Min(999999999, b.NonCash);
        if (Num("Own inputs (gil value)", ref non)) b.NonCash = non;
        int spare = (int)Math.Min(999999999, b.Surplus);
        if (Num("Surplus value held (gil)", ref spare)) b.Surplus = spare;
        Title("Sales   /   " + Date(b.Listed));
        if (b.Sales.Count == 0 && Btn("Mark listed now")) b.Listed = Market.Now;
        Num("HQ produced", ref b.HqUnits, b.Sales.Where(t => t.HQ).Sum(t => t.Units), b.Units - b.Sales.Where(t => !t.HQ).Sum(t => t.Units));
        Num("Sold units", ref tradeQty, 1, 999999); ImGui.SameLine(); Num("Gil each", ref tradePrice);
        Num("Total selling fee", ref tradeFee); ImGui.SameLine(); Toggle("HQ sale", ref tradeHQ);
        Num("Minutes ago", ref tradeAge, 0, 525600);
        if (Next("Record sale"))
        {
            var trade = new Trade(Market.Now - tradeAge * 60000L, tradeQty, tradePrice, tradeFee, tradeHQ);
            b.Sales.Add(trade);
            if (!b.Valid()) { b.Sales.RemoveAt(b.Sales.Count - 1); status = "Check remaining quality, sale time and fees."; }
            else { tradeQty = 1; tradeFee = tradeAge = 0; Touch(); }
        }
        for (int i = 0; i < b.Sales.Count; i++)
        {
            var t = b.Sales[i]; Note($"{Date(t.At)}  /  {t.Units} {(t.HQ ? "HQ" : "NQ")} at {Gil(t.Price)}  /  net {Gil(t.Net)}");
            if (Next("Correct##sale" + i))
            {
                tradeQty = t.Units; tradeFee = t.Fee; tradePrice = t.Price; tradeHQ = t.HQ; tradeAge = (int)((Market.Now - t.At) / 60000);
                b.Sales.RemoveAt(i); break;
            }
        }
        Title("Realized results");
        Note($"Sold {b.Sold} / {b.Units}   /   Stock {b.Left} worth {Gil(b.Cost - b.Allocated(b.Sold))} gil at cost   /   Age {Age(b.Start)}");
        Note($"Revenue {Gil(b.Revenue)}  /  Cash flow {Gil(b.Revenue - b.Cash)}  /  Realized profit {Gil(b.Profit)}  /  Cost of sold units {Gil(b.Allocated(b.Sold))}");
        Note($"Spend vs plan {Gil(b.Cash - b.EstimatedCash)}  /  Net sale variance {Gil(b.Revenue - (long)((decimal)b.Expected * b.Sold / b.Units))}  /  Fees {Gil(b.Sales.Sum(x => (long)x.Fee))}  /  HQ sold {b.Sales.Where(x => x.HQ).Sum(x => x.Units)}");
        var mix = b.Sales.Sum(t => (t.HQ ? b.HQPrice : b.NQPrice) * t.Units);
        var gross = b.Sales.Sum(t => t.Net + t.Fee);
        var predicted = (long)((decimal)b.Expected * b.Sold / b.Units);
        Note($"Quality mix impact {Gil(mix * (100 - b.SellFee) / 100 - predicted)}  /  Price impact {Gil(gross - mix)}  /  Fee impact {Gil(mix * b.SellFee / 100 - b.Sales.Sum(t => (long)t.Fee))}");
        if (Btn("Timers and reports")) Go(11);
        if (Next("Remove batch")) ImGui.OpenPopup("deleteBatch");
        if (ImGui.BeginPopup("deleteBatch"))
        {
            if (Btn("Confirm removal")) { StopTimer(); ws.Journal.RemoveAt(logIndex); Touch(); ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
    }
    static readonly string[] activities = ["Shopping", "Gathering", "Travel", "Crafting"];
    void Performance()
    {
        Toggle("Learn craft times after three measured batches", ref ws.Personal);
        if (selected is { } p)
        {
            Note($"Estimated time per {catalog.Name(p.Id)} craft: {PersonalTime(p)} seconds");
            var s = Prepare(Focus());
            var value = s.Lines.Where(x => x.Key.Route == Route.Gather).Sum(x => Deep.Unit(x.Key.Id) * x.Value);
            if (Gathered(s) > 0) Note($"Gather vs buy: {Gil(value * 3600 / ((long)Gathered(s) * ws.GatherSeconds))} gil saved per hour at market rates.");
        }
        if (!PickBatch()) return;
        var b = ws.Journal[logIndex];
        for (int i = 0; i < 4; i++)
        {
            ImGui.PushID(i);
            if (Btn(timer == i ? "Pause" : "Start"))
            {
                bool start = timer != i; StopTimer();
                if (start) { timerStart = Environment.TickCount64; timer = i; }
            }
            ImGui.SameLine(); Num(activities[i] + " seconds", ref b.Seconds[i], 0, 10000000);
            ImGui.SameLine(); Note($"Plan {b.Forecast[i]}s  {(timer == i ? " + " + (Environment.TickCount64 - timerStart) / 1000 + "s running" : "")}");
            ImGui.PopID();
        }
        Note("Largest overrun: " + activities[Enumerable.Range(0, 4).MaxBy(i => b.Seconds[i] - b.Forecast[i])]);
        if (b.Sales.Count > 0) Note($"First sale {Span(b.Sales.Min(x => x.At) - b.Listed)}   /   Sold out {(b.Left == 0 ? Span(b.Sales.Max(x => x.At) - b.Listed) : "Pending")}   /   Payback {(b.Payback() is long t ? Span(t - b.Start) : "Pending")}");
        if (b.Left == 0 && b.Seconds.Sum() > 0) Note($"This batch: {b.Profit * 3600d / b.Seconds.Sum():N0} gil / active hour");
        Title("Completed batches by job");
        foreach (var group in ws.Journal.Where(b => b.Left == 0 && b.Seconds.Sum() > 0).GroupBy(b => catalog.ByRecipe.GetValueOrDefault(b.Recipe)?.Profession))
            Note($"{group.Key}   /   {group.Count()} batches   /   {group.Sum(x => x.Profit) * 3600d / group.Sum(x => (long)x.Seconds.Sum()):N0} gil / hour");
    }
}
