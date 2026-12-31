using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using System.Numerics;
using System.IO;
using System.Text.Json;

namespace CraftMarket;

public sealed partial class Plugin
{
    uint target;
    long nextWatch;
    int failures;
    string marker = "";
    int pruneStart = 7, pruneEnd = 1;
    List<(uint World, uint Id)> retry = [];
    void FetchDetails(Dictionary<Plan, int> jobs, IEnumerable<uint> worlds, bool recommend = false, bool watch = false, IEnumerable<uint>? only = null)
    {
        if (scan != null) return;
        var ids = (only ?? Sourcing.Dependencies(jobs.Keys, catalog.Recipes)).Where(catalog.Tradable.Contains).Distinct().ToArray();
        var pairs = worlds.Distinct().SelectMany(w => ids.Select(i => (World: w, Id: i))).Distinct().ToArray();
        Request(pairs, jobs, recommend, watch);
    }
    void Request((uint World, uint Id)[] pairs, Dictionary<Plan, int> jobs, bool recommend, bool watch)
    {
        if (scan != null || pairs.Length == 0) return;
        if (pairs.Length > 600) { status = "Select fewer worlds or recipes (600 detailed lookups per request)."; return; }
        scan = new(); var token = scan.Token;
        var snapshot = new Dictionary<Plan, int>(jobs);
        var home = world;
        status = "Checking stacks and sales…";
        foreach (var pair in pairs)
        {
            away.Remove(pair); if (pair.World == world) books.Remove(pair.Id);
        }
        detailed = null; retry.Clear(); routeResult = "";
        _ = Task.Run(async () =>
        {
            int done = 0;
            try
            {
                foreach (var group in pairs.GroupBy(x => x.World))
                    foreach (var batch in group.Chunk(10))
                    {
                        if (done != 0) await Task.Delay(750, token);
                        var list = batch.Select(x => x.Id).ToArray();
                        Depth[] result = [];
                        try { result = await market.Detail(group.Key, list, token); }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            log.Warning(ex, "Stack request failed"); await Task.Delay(4000, token);
                        }
                        var loaded = result;
                        done += list.Length; var current = done;
                        updates.Enqueue(() =>
                        {
                            foreach (var p in batch)
                                if (!loaded.Any(b => b.Item == p.Id)) retry.Add(p);
                            foreach (var book in loaded)
                            {
                                away[(book.World, book.Item)] = book;
                                if (book.World != home) continue;
                                books[book.Item] = book;
                                var q = prices.GetValueOrDefault(book.Item);
                                Sale Update(bool quality, Sale? old)
                                {
                                    var history = book.Trades.Where(t => t.HQ == quality).OrderByDescending(t => t.Time).ToArray();
                                    var unit = book.Offers.Where(l => l.HQ == quality).Select(l => (long)l.Unit).DefaultIfEmpty().Min();
                                    return new(unit, history.Length == 0 ? old?.Average ?? 0 : history.Average(x => x.Unit),
                                        old?.Daily ?? 0, history.FirstOrDefault()?.Unit ?? old?.Last ?? 0, history.FirstOrDefault()?.Time ?? old?.When ?? 0);
                                }
                                prices[book.Item] = new(Update(false, q?.Nq), Update(true, q?.Hq), book.Upload, q?.Checked ?? 0);
                                failed.Remove(book.Item);
                            }
                            Changed(); progress = (float)current / pairs.Length;
                            status = $"Stacks and trades  {current}/{pairs.Length}";
                        });
                    }
                updates.Enqueue(() =>
                {
                    status = $"Detailed records {pairs.Length - retry.Count}/{pairs.Length}. Check coverage in Market details.";
                    failures = retry.Count == 0 ? 0 : Math.Min(4, failures + 1);
                    if (watch) nextWatch = Environment.TickCount64 + ws.Interval * 60000L * (1 << failures);
                    if (recommend) Recommend();
                    if (retry.Count == 0 && pairs.Any(p => p.World == home)) RecordHistory(snapshot);
                    if (ws.Alerts && player.IsLoaded && character == player.ContentId) EvaluateWatches();
                });
            }
            catch (OperationCanceledException) { updates.Enqueue(() => status = "Detail scan stopped."); }
            catch (Exception e) { log.Error(e, "Market detail"); updates.Enqueue(() => status = "Detail scan failed."); }
            finally { updates.Enqueue(Finish); }
        });
    }
    void Evidence()
    {
        if (selected is not { } p) { Note("Choose a recipe in Catalog."); return; }
        var jobs = Focus();
        if (Primary("Refresh detailed prices")) FetchDetails(jobs, [world]);
        if (Next("Retry missing") && scan == null)
        {
            if (retry.Count > 0) Request(retry.ToArray(), jobs, false, false);
            else if (failed.Count > 0) Start([], true, failed.ToArray());
            else status = "No failed price requests.";
        }
        if (Next("Price history")) Go(6);
        if (Num("Buy fee %", ref ws.BuyFee, 0, 50)) Changed();
        ImGui.SameLine(); Num("Sale age (h)", ref ws.SaleHours, 1, 2160);
        Num("Input age (h)", ref ws.InputHours, 1, 2160); ImGui.SameLine(); if (Num("Max spread % (0 off)", ref ws.Volatility, 0, 10000)) dirty = true;
        Num("Sale drop %", ref ws.Drop, 0, 100); ImGui.SameLine(); Num("Input rise %", ref ws.Rise, 0, 1000);
        var e = EstimateFor(p, batches, Deep, Stock(Deep));
        var nq = Income(jobs, false);
        var divisor = (long)e.Units * (100 - fee);
        long? even = divisor > 0 ? (e.Input.Value * 100 + divisor - 1) / divisor : null;
        Note($"Net sales {Gil(e.Income)}  /  NQ net {Gil(nq)}  /  Profit {Gil(e.Profit)}  /  Stress case {Gil(e.Low)}  /  Break-even {Gil(even)} each");
        Note($"Cash {Gil(e.Input.Cash)}  /  Used value {Gil(e.Input.Value)}  /  Leftovers {Gil(e.Input.Waste)} gil");
        Title($"Evidence   /   {World(world)}   /   {(hq ? "HQ" : "NQ")} output");
        Note("Sale estimate = average capped at cheapest listing. Detail uses up to 80 recent trades and 100 listings. Daily volumes come from quick scans.");
        foreach (var id in Sourcing.Dependencies(jobs.Keys, catalog.Recipes).Where(catalog.Tradable.Contains))
        {
            var q = prices.GetValueOrDefault(id); bool quality = id == p.Id ? hq : Deep.RuleFor(id).Hq;
            var sale = quality ? q?.Hq : q?.Nq;
            var name = catalog.Name(id);
            if (!books.TryGetValue(id, out var b))
            {
                Note($"{name}  /  {(retry.Contains((world, id)) || failed.Contains(id) ? "Fetch failed" : q == null ? "Not scanned" : "Unit estimate only")}");
                continue;
            }
            var ev = b.Evidence(quality, ws.SaleHours);
            var offers = b.Offers.Where(l => l.HQ == quality || id != p.Id && !quality).OrderBy(l => l.Unit).ToList();
            var volume = offers.Sum(t => t.Quantity);
            var low = offers.FirstOrDefault()?.Unit;
            ImGui.TextColored(ev.Confidence == "High" ? Mint : ev.Confidence == "Low" ? Amber : Paper, $"{name}   /   {(quality ? "HQ" : "NQ")} trades   /   {ev.Confidence} confidence   /   {ev.Count} sales   /   last {Age(ev.Last)}");
            Note($"{(volume == 0 ? "No listings" : $"{volume} units · {offers.Where(x => x.Unit == low).Sum(x => x.Quantity)} at {low}")}   /   Updated {Age(b.Upload)}   /   {(ev.Count == 0 ? "No trade history" : $"Median {ev.Mid}, spread {ev.Spread}%, average {sale?.Average:N0}, estimate {sale?.Estimate}")}");
            int outliers = b.Trades.Count(t => t.HQ == quality && (t.Unit > 2 * ev.Mid || 2L * t.Unit < ev.Mid));
            if (outliers > 0) Note($"Extreme trades {outliers}  /  trimmed median {ev.Trim}  /  effect on unit median {ev.Mid - ev.Trim}");
            if (b.Total > b.Offers.Length || b.Offers.Length == 100) Note("Partial listing coverage. Best found among returned lots.");
            if (e.Input.Picks.TryGetValue(id, out var pick))
                Note($"Take {string.Join(" + ", pick.Lots.Select(l => $"{l.Quantity} x {l.Unit}"))} and {pick.Shop} NPC units. Spend {Gil(pick.Cash)}{(pick.Limited ? " (bounded search)" : "")}.");
            if (e.Input.Missing.TryGetValue(id, out var need)) Note($"Uncovered units: {Math.Max(0, need - volume)}. Check locks or unavailable sources.");
            if (id == p.Id && sale?.Daily > 0) Note($"Supply covers about {volume / sale.Daily:F1} days at current volume.");
        }
        var risk = e.Input.Lines.Where(x => x.Key.Route == Route.Market).OrderByDescending(x =>
            x.Value * Deep.Unit(x.Key.Id) * (books.GetValueOrDefault(x.Key.Id)?.Evidence(false, ws.InputHours).Spread + 1L ?? 100)).ToArray();
        if (risk.Length > 0) Title("Input to verify first   /   " + catalog.Name(risk[0].Key.Id));
        foreach (var (key, count) in risk)
            Note($"{catalog.Name(key.Id)}  /  Maximum unit cost for {ws.TargetProfit:N0} profit: {Gil(Deep.Unit(key.Id) + (e.Profit - ws.TargetProfit) / count)} gil (linear estimate).");
    }
    void RecordHistory(Dictionary<Plan, int> jobs)
    {
        foreach (var p in jobs.Keys)
        {
            var cost = Costs.Make(p).Cost;
            string basis = $"{useVendors}-{gatherMaterials}-{ws.BuyFee}-{fee}-" + JsonSerializer.Serialize(Rules.OrderBy(x => x.Key)) + "-" + string.Join(",", ws.Exclude.Order());
            basis = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(basis)));
            foreach (var id in Sourcing.Dependencies([p], catalog.Recipes))
            {
                if (!prices.TryGetValue(id, out var q)) continue;
                foreach (var quality in new[] { false, true })
                {
                    var s = quality ? q.Hq : q.Nq;
                    ws.History.Add(new(Market.Now, world, id, quality, s.Listing, s.Last, s.Daily, id == p.Id ? cost : null, p.RecipeId, basis));
                }
            }
        }
        ws.History = ws.History.Where(t => t.Time > Market.Now - ws.Retention * 86400000L).TakeLast(10000).ToList(); Touch();
    }
    void Plot(string title, Tick[] data, Func<Tick, long?> value, Vector4 color)
    {
        var top = data.Select(value).Max() ?? 0; var bottom = data.Select(value).Min() ?? 0;
        Note($"{title}   /   {Gil(bottom)} to {Gil(top)} gil");
        var pos = ImGui.GetCursorScreenPos(); var size = new Vector2(Width, 5 * U);
        var draw = ImGui.GetWindowDrawList(); draw.AddRectFilled(pos, pos + size, Color(RGB(0x07192D)));
        foreach (var time in ws.Marks.Keys.Where(t => t >= data[0].Time && t <= data[^1].Time))
        {
            float x = pos.X + 4 + (size.X - 8) * (time - data[0].Time) / Math.Max(1, data[^1].Time - data[0].Time);
            draw.AddLine(new(x, pos.Y), new(x, pos.Y + size.Y), Color(Amber), 1);
        }
        Vector2? prev = null; long prior = 0;
        foreach (var t in data)
        {
            var n = value(t); if (n == null) { prev = null; continue; }
            var pt = pos + new Vector2(4 + (size.X - 8) * (t.Time - data[0].Time) / Math.Max(1, data[^1].Time - data[0].Time),
                4 + (size.Y - 8) * (top - n.Value) / Math.Max(1, top - bottom));
            if (prev.HasValue && t.Time - prior < 86400000) draw.AddLine(prev.Value, pt, Color(color), 2);
            draw.AddCircleFilled(pt, 3, Color(color)); prev = pt; prior = t.Time;
        }
        ImGui.Dummy(size);
    }
    void History()
    {
        if (selected is not { } p) { Note("Select a recipe first."); return; }
        if (Btn("Save current snapshot")) RecordHistory(Focus());
        if (Next("Refresh & record")) FetchDetails(Focus(), [world]);
        if (Next("Copy CSV"))
            ImGui.SetClipboardText("time_ms,world,item,hq,listing,last_sale,daily,cost,recipe\n" + string.Join("\n", ws.History.Select(x =>
                FormattableString.Invariant($"{x.Time},{x.World},{x.Item},{x.HQ},{x.Listing},{x.Sale},{x.Daily},{x.Cost},{x.Recipe}"))));
        Num("Retention days", ref ws.Retention, 1, 365);
        ImGui.SameLine(); Note($"{ws.History.Count:N0} / 10,000 points  /  {(profileBytes / 1024):N0} KB profile");
        if (Btn("Prune older samples")) ws.History.RemoveAll(x => x.Time < Market.Now - ws.Retention * 86400000L);
        if (ImGui.TreeNode("Delete a time range for this recipe"))
        {
            Num("From days ago", ref pruneStart, 1, 365); ImGui.SameLine(); Num("To days ago", ref pruneEnd, 0, pruneStart);
            if (Btn("Delete selected samples"))
            {
                long time = Market.Now;
                ws.History.RemoveAll(x => x.Recipe == p.RecipeId && x.World == world && x.Time >= time - pruneStart * 86400000L && x.Time <= time - pruneEnd * 86400000L);
                Touch();
            }
            ImGui.TreePop();
        }
        TextBox("Event", ref marker); if (Next("Mark now") && marker != "") ws.Marks[Market.Now] = marker;
        foreach (var (time, text) in ws.Marks.TakeLast(8)) Note($"{Date(time)}   {text}");
        var series = ws.History.Where(x => x.World == world && x.Recipe == p.RecipeId && x.HQ == hq && x.Item == p.Id).ToArray();
        if (series.Length == 0) { Note("No samples here yet. Record after checking prices."); return; }
        Note($"{Date(series[0].Time)} to {Date(series[^1].Time)}   /   {series.Length} samples. Gaps over 24h are disconnected.");
        foreach (var point in ws.Marks.Where(x => x.Key >= series[0].Time && x.Key <= series[^1].Time))
            Note($"Event {Date(point.Key)}: {point.Value}");
        Plot("Lowest listing", series, x => x.Listing > 0 ? x.Listing : null, Cyan);
        Plot("Last trade", series, x => x.Sale > 0 ? x.Sale : null, Gold);
        Plot("Margin at last sale (latest source settings)", series, x => x.Basis == series[^1].Basis && x.Sale > 0 ? x.Sale * p.Yield * (100 - fee) / 100 - x.Cost : null, Mint);
        if (books.TryGetValue(p.Id, out var book))
        {
            Title("Units sold by day   /   sampled trades only");
            foreach (var group in book.Trades.Where(x => x.HQ == hq).GroupBy(x => DateTimeOffset.FromUnixTimeMilliseconds(x.Time).LocalDateTime.Date))
                Note($"{group.Key:d}   {group.Sum(x => x.Quantity)} units from {group.Count()} trades");
        }
        Title("Input price changes   /   last two checks");
        foreach (var x in ws.History.Where(x => x.World == world && x.Recipe == p.RecipeId && !x.HQ && x.Item != p.Id).GroupBy(x => x.Item)
            .Where(x => x.Count() > 1).Select(g => (Id: g.Key, Diff: g.Last().Listing - g.SkipLast(1).Last().Listing)).OrderByDescending(x => Math.Abs(x.Diff)))
            Note($"{catalog.Name(x.Id)}   {x.Diff:+#;-#;0} gil per unit");
    }
}
