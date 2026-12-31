using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using System.Numerics;
using System.IO;
using System.Text.Json;

namespace CraftMarket;

public sealed partial class Plugin
{
    WorkshopState ws = new();
    readonly IUnlockState unlock;
    readonly IAetheryteList teleports;
    readonly IChatGui chat;
    readonly ICondition condition;
    Dictionary<uint, int> hqStock = [];
    Dictionary<uint, Depth> books = [];
    Dictionary<(uint, uint), Depth> away = [];
    Dictionary<uint, Rule> Rules => Merge(ws.Local);
    Dictionary<uint, uint> shops = [];
    Dictionary<uint, bool> known = [];
    HashSet<uint> failed = [];
    Project? undo, preview;
    bool preserve, blocked, pendingSave;
    long nextSave, profileBytes;
    Task saving = Task.CompletedTask;
    string Profile => Path.Combine(pi.ConfigDirectory.FullName, $"workshop-{character}.json");
    int panel;
    static readonly string[] Pages = ["Today", "My plans", "Market details", "Readiness", "Material rules", "Batch sizes", "Price history", "World shopping", "Trip planner", "Craft queue", "Sales journal", "Gil per hour", "Watchlists", "Weekly goals"];
    void Go(int i) { panel = i; Switch(4); }
    static void Note(string s) => ImGui.TextWrapped(s);
    static void Title(string s) { ImGui.Spacing(); ImGui.TextColored(Cyan, s); ImGui.Separator(); }
    static bool Btn(string s) => ImGui.SmallButton(s);
    static bool Next(string s) { ImGui.SameLine(); return Btn(s); }
    bool Num(string label, ref int value, int min = 0, int max = 999999999)
    {
        ImGui.SetNextItemWidth(7 * U);
        if (!ImGui.InputInt(label, ref value, 0, 0)) return false;
        value = Math.Clamp(value, min, max); Touch(); return true;
    }
    static bool TextBox(string label, ref string value)
    { ImGui.SetNextItemWidth(14 * U); return ImGui.InputText(label, ref value, 64); }
    static bool Select(string label, ref int value, string[] options)
    { ImGui.SetNextItemWidth(14 * U); return ImGui.Combo(label, ref value, options, options.Length); }
    static string Date(long ts) => ts <= 0 ? "Unknown" : DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime.ToString("g");
    static string Span(long ms) => ms < 0 ? "-" : TimeSpan.FromMilliseconds(ms).ToString(@"d\d\ hh\h\ mm\m");
    string World(uint id) => id == 0 ? "Select world" : catalog.Worlds.GetValueOrDefault(id) ?? id.ToString();
    static bool Flag(string label, HashSet<string> set, string key)
    {
        bool on = set.Contains(key);
        if (!Toggle(label, ref on)) return false;
        if (on) set.Add(key); else set.Remove(key); return true;
    }
    void Workshop()
    {
        if (ImGui.BeginChild("tools", new Vector2(10.3f * U, 0), true))
        {
            for (int i = 0; i < Pages.Length; i++)
            {
                if (i == 0 || i == 4 || i == 9) Title(i == 0 ? "PLAN" : i == 4 ? "SOURCE" : "TRACK");
                if (ImGui.Selectable(Pages[i], panel == i)) panel = i;
            }
        }
        ImGui.EndChild(); ImGui.SameLine();
        if (ImGui.BeginChild("page" + panel, Vector2.Zero, true))
        {
            ImGui.TextColored(Gold, Pages[panel]); ImGui.SameLine();
            ImGui.TextColored(Soft, selected == null ? "Select a recipe in Catalog" : $"{catalog.Name(selected.Id)}   /   {batches}x");
            ImGui.Separator();
            switch (panel)
            {
                case 0: Today(); break;
                case 1: Library(); break;
                case 2: Evidence(); break;
                case 3: Readiness(); break;
                case 4: Materials(); break;
                case 5: Batching(); break;
                case 6: History(); break;
                case 7: Worlds(); break;
                case 8: Trip(); break;
                case 9: QueuePage(); break;
                case 10: Journal(); break;
                case 11: Performance(); break;
                case 12: WatchPage(); break;
                case 13: Goals(); break;
            }
        }
        ImGui.EndChild();
    }
    Filter CurrentFilter() => new(search, job, sort, minimum, budget, demand, hq, myLevel, fresh, useVendors, gatherMaterials, fee);
    void Apply(Filter f)
    {
        (search, job, sort, minimum, budget, demand, hq, myLevel, fresh, useVendors, gatherMaterials, fee) = f;
        page = 0; Changed();
    }
    void Changed()
    {
        dirty = true; routeResult = ""; schedule = ""; sourcing = null; detailed = null; gatherReport = null; tips.Clear(); Touch();
    }
    void Touch() { if (blocked) return; if (!pendingSave) nextSave = Environment.TickCount64 + 1000; pendingSave = true; }
    void SaveProfile(bool wait)
    {
        if (character != 0 && !blocked && pendingSave)
        {
            ws.Current = Capture(); ws.Filters = CurrentFilter();
            var json = JsonSerializer.Serialize(ws, WorkshopState.Json); var file = Profile; var keep = preserve; profileBytes = System.Text.Encoding.UTF8.GetByteCount(json);
            pendingSave = false; preserve = false;
            saving = saving.ContinueWith(_ =>
            {
                try { WorkshopState.Save(file, json, keep); }
                catch (Exception ex) { log.Error(ex, "Saving workshop"); updates.Enqueue(() => { status = "Profile save failed. Check disk space."; Touch(); }); }
            }, TaskScheduler.Default);
        }
        if (wait) saving.GetAwaiter().GetResult();
    }
    void LoadProfile()
    {
        blocked = false; pendingSave = false; preserve = false;
        try { ws = WorkshopState.Load(Profile, out var warning); preserve = warning.Length > 0; if (preserve) status = "Restored profile backup."; }
        catch (Exception ex) { blocked = true; ws = new(); log.Error(ex, "Profile recovery"); }
        selected = null; undo = preview = null; known.Clear(); hqStock.Clear(); owned.Clear(); away.Clear();
        target = 0; material = 0; previous.Clear(); panel = 0; tab = 0; planName = "New plan"; groupName = "My watchlist"; marker = ""; reasons = ""; editItem = 0;
        tradeQty = units = 1; tradeFee = tradeAge = tradePrice = unitPrice = purchaseFee = 0; purchase = "Materials"; logIndex = 0; timer = -1; nextWatch = 0; ws.SkippedWorlds.Clear();
        ReloadShops(); Apply(ws.Filters);
        if (ws.Current != null)
        {
            Restore(ws.Current);
            if (ws.Current.Orders.Length > 0) preview = ws.Current;
        }
    }
    void ReloadShops()
    {
        shops = ws.Exclude.Count == 0 ? catalog.Vendors.Prices : catalog.Vendors.Prices.Where(pair =>
            catalog.Vendors.Offers[pair.Key].Any(Allowed)).ToDictionary();
        Changed();
    }
    bool Allowed(Vendor v) => !v.Restricted && v.Place != null && !ws.Exclude.Contains(v.Name) && !ws.Exclude.Contains(v.Place.Zone);
    Sourcing? detailed;
    Sourcing Engine(Dictionary<uint, Rule> rules, bool deep = true, bool? npc = null, bool? gather = null) =>
        new(prices, shops, catalog.Recipes, catalog.GatheringItems, npc ?? useVendors, gather ?? gatherMaterials, rules, ws.BuyFee, deep ? books : null);
    Sourcing Deep => detailed ??= Engine(Rules);
    Dictionary<uint, int> Stock(Sourcing engine, bool allocate = true)
    {
        var stock = new Dictionary<uint, int>(owned);
        var premium = new Dictionary<uint, int>(hqStock);
        if (allocate)
            foreach (var p in ws.Library.Values.Where(x => x.Allocate))
            {
                var policy = Engine(Merge(p.Rules), true, p.Vendors, p.Gather);
                var forPlan = new Dictionary<uint, int>(stock);
                foreach (var id in policy.HQItems) forPlan[id] = premium.GetValueOrDefault(id);
                var supplies = policy.Prepare(Resolve(p), forPlan);
                foreach (var (id, n) in supplies.Consumed)
                {
                    stock[id] = Math.Max(0, stock.GetValueOrDefault(id) - n);
                    premium[id] = policy.RuleFor(id).Hq ? Math.Max(0, premium.GetValueOrDefault(id) - n) : Math.Min(stock[id], premium.GetValueOrDefault(id));
                }
            }
        foreach (var id in engine.HQItems) stock[id] = premium.GetValueOrDefault(id);
        return stock;
    }
    Dictionary<uint, Rule> Merge(Dictionary<uint, Rule> local)
    {
        var result = new Dictionary<uint, Rule>(ws.Rules);
        foreach (var (id, r) in local) result[id] = r;
        return result;
    }
    Dictionary<Plan, int> Focus() => selected is { } p ? new() { { p, batches } } : [];
    Dictionary<Plan, int> Work() => basket.Count > 0 ? basket : Focus();
    Supplies Prepare(Dictionary<Plan, int> jobs) => Deep.Prepare(jobs, Stock(Deep));
    Project Capture() => new(basket.Select(x => new Order(x.Key.RecipeId, x.Value, x.Key.Id)).ToArray(), hq, new(ws.Local),
        Sourcing.Dependencies(basket.Keys, catalog.Recipes).ToDictionary(i => i, i => owned.GetValueOrDefault(i)), Market.Now, useVendors, gatherMaterials);
    Dictionary<Plan, int> Resolve(Project p)
    {
        Dictionary<Plan, int> result = [];
        foreach (var o in p.Orders)
            if (catalog.ByRecipe.TryGetValue(o.Recipe, out var r) && r.Id == o.Item && o.Count is > 0 and <= 999) result[r] = o.Count;
        return result;
    }
    void Restore(Project p)
    {
        basket.Clear(); foreach (var pair in Resolve(p)) basket.Add(pair.Key, pair.Value);
        hq = p.HQ; ws.Local = new(p.Rules); useVendors = p.Vendors; gatherMaterials = p.Gather; Changed();
        if (basket.Count != p.Orders.Length) status = "Some recipes have changed. Review My plans before buying.";
    }
    void Before() { undo = Capture(); ws.Acquired.Clear(); routeResult = ""; gatherReport = null; Touch(); }
    string planName = "New plan";
    void Library()
    {
        Note("The active shopping list is saved per character. Named plans are independent snapshots. Prices are always recalculated.");
        TextBox("Name", ref planName);
        if (Next("Save as new") && planName.Trim() != "" && basket.Count > 0)
        {
            if (!ws.Library.TryAdd(planName, Capture())) status = "Name already used. Pick another name.";
            else Touch();
        }
        if (Next("Save filter") && planName.Trim() != "") { ws.Presets[planName] = CurrentFilter(); Touch(); }
        if (Btn("Undo list edit") && undo != null) { var prior = undo; Before(); Restore(prior); }
        if (Next("Clear list")) { Before(); basket.Clear(); ws.Local.Clear(); Changed(); }
        if (Next("Copy recipes")) ImGui.SetClipboardText("CM1:" + JsonSerializer.Serialize(Capture().Orders));
        if (Next("Preview import"))
        {
            try
            {
                var text = ImGui.GetClipboardText();
                if (text.Length > 65536 || !text.StartsWith("CM1:")) throw new InvalidDataException();
                var orders = JsonSerializer.Deserialize<Order[]>(text[4..])!;
                var p = new Project(orders, false, [], [], 0);
                if (orders.Length is 0 or > 200 || Resolve(p).Count != orders.Length) throw new InvalidDataException();
                preview = p;
            }
            catch { status = "Invalid or incompatible recipe list."; preview = null; }
        }
        if (preview is { } candidate)
        {
            Title("Preview   /   " + Date(candidate.Saved));
            foreach (var o in candidate.Orders)
            {
                Note($"{o.Count}x {catalog.Name(o.Item)}");
                if (catalog.ByRecipe.GetValueOrDefault(o.Recipe)?.Id != o.Item)
                {
                    ImGui.TextColored(Amber, "Missing recipe. Choose a replacement.");
                    foreach (var alt in catalog.Recipes.GetValueOrDefault(o.Item) ?? [])
                        if (Btn($"{alt.Profession} #{alt.RecipeId}")) preview = candidate with { Orders = candidate.Orders.Select(x => x == o ? o with { Recipe = alt.RecipeId } : x).ToArray() };
                }
            }
            foreach (var (id, n) in candidate.Stock.Where(x => owned.GetValueOrDefault(x.Key) != x.Value))
                Note($"{catalog.Name(id)}   {n} -> {owned.GetValueOrDefault(id)} in inventory");
            Note("Check prices after opening this plan.");
            if (Btn("Load into shopping list") && Resolve(candidate).Count == candidate.Orders.Length)
            {
                Before();
                foreach (var key in ws.Library.Where(pair => pair.Value == candidate).Select(pair => pair.Key).ToArray())
                    ws.Library[key] = candidate with { Allocate = false };
                Restore(candidate); preview = null; Switch(3);
            }
            if (Next("Cancel")) preview = null;
        }
        Title("Saved plans   /   compare today's costs");
        foreach (var (key, p) in ws.Library.ToArray())
        {
            ImGui.PushID(key);
            var engine = Engine(Merge(p.Rules), true, p.Vendors, p.Gather);
            var jobs = Resolve(p); var supplies = engine.Prepare(jobs, Stock(engine, false));
            Note($"{key}  /  {jobs.Count} recipes  /  {Gil(supplies.Cash)} gil to spend  /  profit {Gil(Income(jobs, p.HQ) - supplies.Value)}");
            if (Btn("Preview")) preview = p;
            if (Next("Replace with active")) ImGui.OpenPopup("overwrite");
            if (ImGui.BeginPopup("overwrite"))
            {
                Note("Overwrite this saved plan with the current shopping list?");
                if (Btn("Confirm") && basket.Count > 0) { ws.Library[key] = Capture(); Changed(); ImGui.CloseCurrentPopup(); }
                ImGui.EndPopup();
            }
            if (Next("Duplicate")) { var clone = key + " copy"; while (ws.Library.ContainsKey(clone)) clone += " 2"; ws.Library[clone] = p with { Allocate = false }; Touch(); }
            if (Next(p.Allocate ? "Release stock" : "Reserve stock")) { ws.Library[key] = p with { Allocate = !p.Allocate }; Changed(); }
            if (Next("Move to first"))
            {
                var entries = ws.Library.ToArray(); ws.Library.Clear(); ws.Library.Add(key, p);
                foreach (var x in entries) ws.Library.TryAdd(x.Key, x.Value);
                Changed();
            }
            if (Next("Delete")) { preview = p; ws.Library.Remove(key); Changed(); }
            ImGui.PopID();
        }
        Title("Filter presets");
        foreach (var pair in ws.Presets.ToArray())
        {
            if (Btn("Apply " + pair.Key)) Apply(pair.Value);
            if (Next("Remove##preset" + pair.Key)) ws.Presets.Remove(pair.Key);
        }
        Title("Favorite recipes");
        foreach (var (id, quality) in ws.Favorites.ToArray())
            if (catalog.ByRecipe.TryGetValue(id, out var r))
            {
                if (Btn($"{catalog.Name(r.Id)} / {r.Profession} {(quality ? "HQ" : "NQ")}##{id}")) { selected = r; batches = 1; hq = quality; Switch(2); }
                if (Next("Unpin##" + id)) ws.Favorites.Remove(id);
            }
    }
}
