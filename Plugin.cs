using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Game.Inventory;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ClassJob = Lumina.Excel.Sheets.ClassJob;
using System.Collections.Concurrent;
using System.Numerics;
using System.IO;

namespace CraftMarket;

public sealed partial class Plugin : IDalamudPlugin
{
    readonly IDalamudPluginInterface pi;
    readonly ICommandManager commands;
    readonly IPlayerState player;
    readonly IGameInventory inventory;
    readonly IDataManager data;
    readonly IPluginLog log;
    readonly Market market = new();
    readonly Task<Catalog> loading;
    readonly ConcurrentQueue<Action> updates = new();
    readonly Dictionary<uint, int> owned = [];
    readonly int[] levels = new int[8];
    readonly Dictionary<Plan, int> basket = [];
    Dictionary<uint, Quote> prices = [];
    List<Result> rows = [];
    Catalog catalog = null!;
    CancellationTokenSource? scan;
    uint world;
    ulong character;
    long nextSnapshot;
    string status = "", search = "";
    bool visible, dirty = true, hq, myLevel, fresh;
    int tab, previousList, page, job, sort, minimum = 1000, budget, fee = 5, batches = 1;
    float demand = 0.1f;
    Plan? selected;
    const int PageSize = 40;
    static readonly Vector4 Mint = new(0.36f, 0.9f, 0.72f, 1);
    static readonly Vector4 Gold = new(1, 0.8f, 0.4f, 1);
    static readonly string[] Sorts = ["Difficulty", "Profit", "Units sold per day", "Return on investment", "Cost", "Name"];
    static readonly string[] Professions = ["All jobs", .. Catalog.Jobs];
    static readonly string[] Tabs = ["Opportunities", "Catalog", "Recipe", "Shopping list"];
    static readonly GameInventoryType[] Bags = [GameInventoryType.Inventory1,GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,GameInventoryType.Inventory4,GameInventoryType.Crystals];

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IPlayerState player,
        IGameInventory inventory, IDataManager data, IPluginLog log)
    {
        this.pi = pi; this.commands = commands; this.player = player; this.inventory = inventory;
        this.data = data; this.log = log;
        var excel = data.Excel;
        loading = Task.Run(() => new Catalog(excel));
        foreach (var cmd in new[] { "/craftmarket", "/gils" })
            commands.AddHandler(cmd, new CommandInfo((_, _) => visible = !visible) { HelpMessage = "Toggle Craft & Market." });
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Open;
    }

    void Open() => visible = true;
    public void Dispose()
    {
        pi.UiBuilder.Draw -= Draw;
        pi.UiBuilder.OpenMainUi -= Open;
        commands.RemoveHandler("/craftmarket");
        commands.RemoveHandler("/gils");
        scan?.Cancel();
        market.Dispose();
    }

    string CachePath(uint id) => Path.Combine(pi.ConfigDirectory.FullName, $"world-{id}.json");
    void SetWorld(uint id)
    {
        world = id;
        prices = [];
        dirty = true;
        status = "Loading cached prices…";
        var file = CachePath(id);
        scan = new();
        _ = Task.Run(() =>
        {
            try
            {
                var saved = Market.Load(file);
                updates.Enqueue(() => { prices = saved; status = saved.Count == 0 ? "Scan the market or open the catalog." : $"Loaded {saved.Count:N0} cached prices."; });
            }
            catch (Exception e) { updates.Enqueue(() => status = "Could not load cached prices: " + e.Message); }
            finally { updates.Enqueue(Finish); }
        });
    }

    void Finish()
    {
        dirty = true;
        scan?.Dispose();
        scan = null;
    }

    void Start(IEnumerable<Plan> plans, bool force)
    {
        if (scan != null || world == 0) return;
        var now = Market.Now;
        var ids = plans.SelectMany(p => p.Parts.Select(x => x.Id).Prepend(p.Id))
            .Where(catalog.Tradable.Contains).Distinct()
            .Where(i => force || !prices.TryGetValue(i, out var q) || now - q.Checked > 900000).ToArray();
        if (ids.Length == 0) { status = "Nothing to scan. Prices fetched in the last 15 minutes are cached."; return; }
        var copy = new Dictionary<uint, Quote>(prices);
        var target = world;
        var path = CachePath(target);
        scan = new();
        var token = scan.Token;
        status = $"Universalis   0 / {ids.Length:N0}";
        _ = Task.Run(async () =>
        {
            try
            {
                int received = 0;
                await market.Scan(target, ids, path, copy, (result, n) =>
                {
                    received += result.Count;
                    updates.Enqueue(() =>
                    {
                        for (int i = Math.Max(0, ((n - 1) / 80) * 80); i < n; i++) prices.Remove(ids[i]);
                        foreach (var pair in result) prices[pair.Key] = pair.Value;
                        status = $"Universalis   {n:N0} / {ids.Length:N0}";
                        dirty = true;
                    });
                }, token);
                updates.Enqueue(() => status = $"Universalis   {received:N0} / {ids.Length:N0} records loaded.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            { updates.Enqueue(() => status = "Scan stopped. Prices already fetched have been saved."); }
            catch (Exception e) { updates.Enqueue(() => { log.Error(e, "Market scan"); status = "Could not load or save prices: " + e.Message; }); }
            finally { updates.Enqueue(Finish); }
        });
    }

    void Snapshot()
    {
        if (!player.IsLoaded) return;
        if (character != player.ContentId)
        {
            if (scan != null) { scan.Cancel(); return; }
            character = player.ContentId;
            basket.Clear(); nextSnapshot = 0;
            SetWorld(player.HomeWorld.RowId);
        }
        if (Environment.TickCount64 < nextSnapshot) return;
        nextSnapshot = Environment.TickCount64 + 2000;
        var jobs = data.GetExcelSheet<ClassJob>();
        for (int i = 0; i < 8; i++)
        {
            var level = player.GetClassJobLevel(jobs.GetRow((uint)i + 8));
            if (levels[i] != level) dirty = true;
            levels[i] = level;
        }
        owned.Clear();
        foreach (var bag in Bags)
            foreach (var item in inventory.GetInventoryItems(bag))
                if (item.BaseItemId > 0 && !item.IsCollectable)
                    owned[item.BaseItemId] = owned.GetValueOrDefault(item.BaseItemId) + (int)item.Quantity;
    }

    void Draw()
    {
        while (updates.TryDequeue(out var update)) update();
        if (!visible) return;
        ImGui.SetNextWindowSize(new Vector2(1040, 690), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Craft & Market###CraftMarket", ref visible)) { ImGui.End(); return; }
        try
        {
            if (!loading.IsCompletedSuccessfully)
            {
                ImGui.TextWrapped(loading.Exception?.GetBaseException().Message ?? "Loading recipes and material sources…");
                return;
            }
            catalog = loading.Result;
            if (!player.IsLoaded) { ImGui.TextUnformatted("Log in to use Craft & Market."); return; }
            Snapshot();
            Header();
            ImGui.Separator();
            if (tab <= 1) ListView();
            else if (tab == 2) Detail();
            else Shopping();
        }
        finally { ImGui.End(); }
    }

    void Switch(int index)
    {
        if (index <= 1)
        {
            if (previousList != index) page = 0;
            previousList = index;
        }
        tab = index;
        dirty = true;
    }
    void Header()
    {
        ImGui.SetNextItemWidth(160);
        ImGui.BeginDisabled(scan != null);
        if (ImGui.BeginCombo("##world", catalog.Worlds.GetValueOrDefault(world) ?? "Select world"))
        {
            foreach (var w in catalog.Worlds.OrderBy(x => x.Value))
                if (ImGui.Selectable(w.Value, w.Key == world)) SetWorld(w.Key);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("Scan all items")) Start(catalog.All, false);
        ImGui.SameLine();
        if (ImGui.Button("Scan filtered items")) Start(Matching(), false);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Scans items matching the name, job, level and HQ filters. Price and sales filters apply after the scan.");
        ImGui.EndDisabled();
        if (scan != null) { ImGui.SameLine(); if (ImGui.Button("Stop")) scan?.Cancel(); }
        ImGui.TextWrapped(status);
        for (int i = 0; i < Tabs.Length; i++)
        {
            if (i != 0) ImGui.SameLine();
            if (tab == i) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.09f, .42f, .37f, 1));
            bool click = ImGui.Button(i == 3 ? $"{Tabs[i]} ({basket.Count})" : Tabs[i]);
            if (tab == i) ImGui.PopStyleColor();
            if (click) Switch(i);
        }
        ImGui.SameLine();
        if (ImGui.Checkbox("HQ output", ref hq)) { dirty = true; page = 0; }
        ImGui.SameLine(); ImGui.SetNextItemWidth(95);
        if (ImGui.InputInt("Fee %", ref fee)) { fee = Math.Clamp(fee, 0, 100); dirty = true; }
    }

    IEnumerable<Plan> Matching() => catalog.All.Where(p =>
        (job == 0 || p.Job == job - 1) && (!myLevel || levels[p.Job] >= p.Level) &&
        (!hq || p.Hq) && catalog.Name(p.Id).Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));

    void Rebuild()
    {
        var query = Matching().Select(p => Result.Calculate(p, prices, hq, fee));
        if (tab == 0) query = query.Where(r => r.Profit >= minimum && r.Sale?.Daily >= demand &&
            (budget == 0 || r.Cost <= budget) && (!fresh || r.Oldest >= Market.Now - 86400000));
        var ordered = sort switch
        {
            1 => query.OrderByDescending(r => r.Profit),
            2 => query.OrderByDescending(r => r.Sale?.Daily),
            3 => query.OrderByDescending(r => r.Cost > 0 ? (double?)r.Profit / r.Cost : null),
            4 => query.OrderBy(r => r.Cost ?? long.MaxValue),
            5 => query.OrderBy(r => catalog.Name(r.Plan.Id)),
            _ => query.OrderBy(r => r.Plan.Difficulty)
        };
        rows = ordered.ThenByDescending(r => r.Profit).ThenBy(r => r.Plan.RecipeId).ToList();
        page = Math.Min(page, Math.Max(0, (rows.Count - 1) / PageSize));
        dirty = false;
    }

    static string Gil(long? value) => value?.ToString("N0") ?? "–";
    static string Age(long time)
    {
        if (time <= 0) return "?";
        var minutes = Math.Max(0, (Market.Now - time) / 60000);
        return minutes < 60 ? $"{minutes} min" : minutes < 1440 ? $"{minutes / 60} h" : $"{minutes / 1440} d";
    }

    void ListView()
    {
        ImGui.SetNextItemWidth(220);
        bool changed = ImGui.InputTextWithHint("##find", "Item name", ref search, 120);
        ImGui.SameLine(); ImGui.SetNextItemWidth(120);
        changed |= ImGui.Combo("##job", ref job, Professions, Professions.Length);
        ImGui.SameLine(); ImGui.SetNextItemWidth(165);
        changed |= ImGui.Combo("Sort by", ref sort, Sorts, Sorts.Length);
        ImGui.SameLine(); changed |= ImGui.Checkbox("Within my levels", ref myLevel);
        if (tab == 0)
        {
            ImGui.SetNextItemWidth(120);
            changed |= ImGui.InputInt("Min. profit", ref minimum, 1000, 10000);
            ImGui.SameLine(); ImGui.SetNextItemWidth(125);
            changed |= ImGui.InputInt("Budget (0 = unlimited)", ref budget, 10000, 100000);
            budget = Math.Max(0, budget);
            ImGui.SameLine(); ImGui.SetNextItemWidth(85);
            changed |= ImGui.InputFloat("Min. units/day", ref demand, 0, 0, "%.2f");
            demand = Math.Max(0, demand);
            ImGui.SameLine(); changed |= ImGui.Checkbox("Last 24h", ref fresh);
        }
        if (changed) { dirty = true; page = 0; }
        if (dirty) Rebuild();
        var pages = Math.Max(1, (rows.Count + PageSize - 1) / PageSize);
        if (ImGui.Button("<") && page > 0) page--;
        ImGui.SameLine(); ImGui.TextUnformatted($"{page + 1} / {pages}"); ImGui.SameLine();
        if (ImGui.Button(">") && page + 1 < pages) page++;
        ImGui.SameLine(); ImGui.TextDisabled($"{rows.Count:N0} recipes   ·   Unit price, cost and profit per craft   ·   Age of oldest price");
        if (rows.Count == 0)
        {
            ImGui.TextWrapped(tab == 0 ? "Scan the market or adjust your filters. The catalog also shows recipes without prices or sales history." : "No recipes match your filters.");
            return;
        }
        if (!ImGui.BeginTable("offers", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV)) return;
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3);
        foreach (var col in new[] { "Job / Lv.", "Difficulty", "Price", "Cost", "Profit", "Units/day", "Age" })
            ImGui.TableSetupColumn(col, ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupScrollFreeze(0, 1); ImGui.TableHeadersRow();
        foreach (var r in rows.Skip(page * PageSize).Take(PageSize))
        {
            var p = r.Plan;
            ImGui.TableNextRow(); ImGui.TableNextColumn();
            if (ImGui.Selectable($"{catalog.Name(p.Id)}##{p.RecipeId}", false, ImGuiSelectableFlags.SpanAllColumns))
            { selected = p; batches = 1; Switch(2); }
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{p.Profession} {p.Level}");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Difficulty.ToString());
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Lower scores mean easier recipes. The score reflects level, stars, ingredient count, required books, specialist status and Expert difficulty.");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(r.Sale?.Estimate > 0 ? Gil(r.Sale.Estimate) : "–");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(Gil(r.Cost));
            ImGui.TableNextColumn(); ImGui.TextColored(r.Profit > 0 ? Mint : Gold, Gil(r.Profit));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(r.Sale?.Daily.ToString("N2") ?? "–");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(Age(r.Oldest));
        }
        ImGui.EndTable();
    }
}




