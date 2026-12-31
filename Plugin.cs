using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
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
    readonly IGameGui gameGui;
    bool useVendors = true, gatherMaterials = true;
    Sourcing? sourcing;
    Sourcing Costs => sourcing ??= Engine(Rules, false);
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
    bool scrollTop;
    static readonly string[] Sorts = ["Difficulty", "Profit", "Units sold per day", "Return on investment", "Cost", "Name"];
    static readonly string[] Professions = ["All jobs", .. Catalog.Jobs];
    static readonly string[] Tabs = ["Opportunities", "Catalog", "Recipe", "Shopping list", "Workshop"];
    static readonly GameInventoryType[] Bags = [GameInventoryType.Inventory1,GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,GameInventoryType.Inventory4,GameInventoryType.Crystals];

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IPlayerState player,
        IGameInventory inventory, IDataManager data, IPluginLog log, IGameGui gameGui, IUnlockState unlock, IAetheryteList teleports, IChatGui chat, ICondition condition)
    {
        this.pi = pi; this.commands = commands; this.player = player; this.inventory = inventory;
        this.data = data; this.log = log;
        this.gameGui = gameGui;
        this.unlock = unlock; this.teleports = teleports; this.chat = chat; this.condition = condition;
        var game = data.GameData;
        loading = Task.Run(() => new Catalog(game.Excel, game));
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
        StopTimer();
        SaveProfile(true);
        market.Dispose();
    }

    string CachePath(uint id) => Path.Combine(pi.ConfigDirectory.FullName, $"world-{id}.json");
    void SetWorld(uint id)
    {
        world = id; books.Clear(); failed.Clear(); retry.Clear(); Changed();
        prices = [];
        sourcing = null;
        dirty = true;
        status = "Loading cached prices…";
        var file = CachePath(id);
        scan = new();
        _ = Task.Run(() =>
        {
            try
            {
                var saved = Market.Load(file);
                updates.Enqueue(() => { prices = saved; Changed(); status = saved.Count == 0 ? "Scan the market or open the catalog." : $"Loaded {saved.Count:N0} cached prices."; });
            }
            catch (Exception e) { updates.Enqueue(() => status = "Could not load cached prices: " + e.Message); }
            finally { updates.Enqueue(Finish); }
        });
    }

    void Finish()
    {
        progress = 0;
        dirty = true;
        scan?.Dispose();
        scan = null;
    }

    void Start(IEnumerable<Plan> plans, bool force, uint[]? retryIds = null)
    {
        if (scan != null || world == 0) return;
        var now = Market.Now;
        var ids = (retryIds ?? Sourcing.Dependencies(plans, catalog.Recipes))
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
                        foreach (var pair in result) { failed.Remove(pair.Key); books.Remove(pair.Key); away.Remove((world, pair.Key)); }
                        foreach (var id in ids.Skip(Math.Max(0, ((n - 1) / 80) * 80)).Take(80)) if (!result.ContainsKey(id)) failed.Add(id);
                        Changed();
                        progress = (float)n / ids.Length;
                        status = $"Universalis   {n:N0} / {ids.Length:N0}";
                        dirty = true;
                    });
                }, token);
                updates.Enqueue(() => status = $"Universalis   {received:N0} / {ids.Length:N0} records loaded.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            { updates.Enqueue(() => status = "Scan stopped. Prices already fetched have been saved."); }
            catch (Exception e) { updates.Enqueue(() => { failed.UnionWith(ids.Where(id => !prices.TryGetValue(id, out var q) || q.Checked < now)); log.Error(e, "Market scan"); status = "Could not load or save prices: " + e.Message; }); }
            finally { updates.Enqueue(Finish); }
        });
    }

    void Snapshot()
    {
        if (!player.IsLoaded) return;
        if (character != player.ContentId)
        {
            if (scan != null) { scan.Cancel(); return; }
            StopTimer(); SaveProfile(true);
            character = player.ContentId;
            basket.Clear(); gatherReport = null; nextSnapshot = 0;
            SetWorld(player.HomeWorld.RowId);
            LoadProfile();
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
        owned.Clear(); hqStock.Clear();
        foreach (var bag in Bags)
            foreach (var item in inventory.GetInventoryItems(bag))
                if (item.BaseItemId > 0 && !item.IsCollectable)
                {
                    owned[item.BaseItemId] = owned.GetValueOrDefault(item.BaseItemId) + (int)item.Quantity;
                    if (item.IsHq) hqStock[item.BaseItemId] = hqStock.GetValueOrDefault(item.BaseItemId) + (int)item.Quantity;
                }
    }

    long nextProbe;
    bool ShouldLoadProfile()
    {
        if (Environment.TickCount64 < nextProbe) return false;
        nextProbe = Environment.TickCount64 + 10000;
        return File.Exists(Path.Combine(pi.ConfigDirectory.FullName, $"workshop-{player.ContentId}.json"));
    }

    void Draw()
    {
        while (updates.TryDequeue(out var update))
        {
            try { update(); }
            catch (Exception e) { log.Error(e, "Workshop update"); status = "Could not process this update. Check your plan."; }
        }
        if (character == 0 && !visible && player.IsLoaded && player.ContentId != 0 && loading.IsCompletedSuccessfully && scan == null && ShouldLoadProfile())
        {
            catalog = loading.Result;
            Snapshot();
        }
        if (character != 0 && (!player.IsLoaded || character != player.ContentId))
        {
            StopTimer(); SaveProfile(true);
            if (scan != null) scan.Cancel();
            character = 0; nextProbe = 0;
        }
        if (pendingSave && Environment.TickCount64 >= nextSave) SaveProfile(false);
        if (character != 0 && player.IsLoaded && player.ContentId == character && ws.Alerts) Monitor();
        if (!visible) return;
        Theme();
        try
        {
            ImGui.SetNextWindowSizeConstraints(new Vector2(59 * U, 31 * U), new Vector2(float.MaxValue));
            ImGui.SetNextWindowSize(new Vector2(70 * U, 46 * U), ImGuiCond.FirstUseEver);
            if (!ImGui.Begin("Craft & Market###CraftMarket", ref visible)) { ImGui.End(); return; }
            try { Content(); }
            finally { ImGui.End(); }
        }
        finally { EndTheme(); }
    }

    void Content()
    {
        if (!loading.IsCompletedSuccessfully)
        {
            ImGui.TextWrapped(loading.Exception?.GetBaseException().Message ?? "Loading recipes and material sources…");
            return;
        }
        catalog = loading.Result;
        if (!player.IsLoaded) { ImGui.TextUnformatted("Log in to use Craft & Market."); return; }
        Snapshot();
        if (player.ContentId != character || character == 0) return;
        if (blocked) ImGui.TextColored(Amber, "Profile unavailable. Changes will not be saved.");
        Header();
        SourcingBar();
        ImGui.Separator();
        if (tab <= 1) ListView();
        else if (tab == 2) Detail();
        else if (tab == 3) Shopping();
        else Workshop();
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && (ImGui.IsMouseReleased(ImGuiMouseButton.Left) || ImGui.IsAnyItemActive())) Touch();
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
    IEnumerable<Plan> Matching() => catalog.All.Where(p =>
        (job == 0 || p.Job == job - 1) && (!myLevel || levels[p.Job] >= p.Level) &&
        (!hq || p.Hq) && catalog.Name(p.Id).Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));

    void Rebuild()
    {
        var query = Matching().Select(p => Result.Calculate(p, prices, hq, fee, Costs));
        if (tab == 0) query = query.Where(r => r.Profit >= minimum && r.Sale?.Daily >= demand &&
            (budget == 0 || r.Cost <= budget) && (!fresh || r.Oldest >= Market.Now - 86400000) && Passes(r.Plan));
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

    static string Gil(long? value) => value?.ToString("N0") ?? "-";
    static string Age(long time)
    {
        if (time <= 0) return "?";
        var minutes = Math.Max(0, (Market.Now - time) / 60000);
        return minutes < 60 ? $"{minutes} min" : minutes < 1440 ? $"{minutes / 60} h" : $"{minutes / 1440} d";
    }

    void Filters()
    {
        bool changed = false;
        if (ImGui.BeginTable("filters", 4, ImGuiTableFlags.SizingStretchProp))
        {
            foreach (var weight in new[] { 1.35f, 1f, 1.15f, 1f })
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthStretch, weight);
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
            changed |= ImGui.InputTextWithHint("##find", "Search by item name", ref search, 120);
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
            changed |= ImGui.Combo("##job", ref job, Professions, Professions.Length);
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
            changed |= ImGui.Combo("##sort", ref sort, Sorts, Sorts.Length);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sort recipes by this column");
            ImGui.TableNextColumn();
            changed |= Toggle("Within my levels", ref myLevel);
            if (tab == 0)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextColored(Soft, "Min. profit");
                ImGui.SameLine(); ImGui.SetNextItemWidth(-1);
                changed |= ImGui.InputInt("##min", ref minimum, 0, 0);
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextColored(Soft, "Budget");
                ImGui.SameLine(); ImGui.SetNextItemWidth(-1);
                changed |= ImGui.InputInt("##budget", ref budget, 0, 0);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Maximum cost per craft in gil. Set to 0 for no limit.");
                budget = Math.Max(0, budget);
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextColored(Soft, "Min. units/day");
                ImGui.SameLine(); ImGui.SetNextItemWidth(-1);
                changed |= ImGui.InputFloat("##daily", ref demand, 0, 0, "%.2f");
                demand = Math.Max(0, demand);
                ImGui.TableNextColumn();
                changed |= Toggle("Last 24h", ref fresh);
            }
            ImGui.EndTable();
        }
        if (changed) { tips.Clear(); dirty = true; page = 0; scrollTop = true; }
    }

    static readonly string[] Columns = ["Item", "Job / Lv.", "Difficulty", "Price", "Cost", "Profit", "Units/day", "Age"];
    void ListView()
    {
        Filters();
        if (dirty) Rebuild();
        var pages = Math.Max(1, (rows.Count + PageSize - 1) / PageSize);
        ImGui.Separator();
        if (rows.Count == 0)
        {
            Empty(FontAwesomeIcon.SearchDollar, prices.Count == 0 && tab == 0 ? "Find your first opportunity" : "No matching recipes",
                tab == 0 ? "Scan the market or adjust your filters. The catalog also shows recipes without prices or sales history." : "Try another item name, job or quality.");
            if (tab == 0 && ImGui.Button("Browse catalog")) Switch(1);
            return;
        }
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Cyan, $"{rows.Count:N0} recipes");
        ImGui.SameLine(); ImGui.TextColored(Soft, "Price per unit   ·   Cost and profit per craft");
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, Width - 12 * U));
        ImGui.BeginDisabled(page == 0);
        if (ImGui.Button("<")) { page--; scrollTop = true; }
        ImGui.EndDisabled(); ImGui.SameLine();
        ImGui.TextUnformatted($"{page + 1} / {pages}");
        ImGui.SameLine(); ImGui.BeginDisabled(page + 1 >= pages);
        if (ImGui.Button(">")) { page++; scrollTop = true; }
        ImGui.EndDisabled();
        if (!ImGui.BeginTable("marketRows", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable)) return;
        if (scrollTop) { ImGui.SetScrollY(0); scrollTop = false; }
        foreach (var col in Columns)
            ImGui.TableSetupColumn(col, ImGuiTableColumnFlags.WidthStretch, col switch { "Item" => 3.2f, "Age" => .8f, "Price" or "Cost" or "Profit" => 1.23f, _ => 1f });
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        for (int i = 0; i < Columns.Length; i++)
        {
            ImGui.TableNextColumn();
            if (i < 2) ImGui.TextColored(Cyan, Columns[i]);
            else Amount(Columns[i], Cyan);
            if (i == 2 && ImGui.IsItemHovered()) ImGui.SetTooltip("Lower scores mean easier recipes. Includes level, stars, ingredients, books, specialization and Expert difficulty.");
            if (i == 7 && ImGui.IsItemHovered()) ImGui.SetTooltip("Age of the oldest price used for this recipe.");
        }
        foreach (var r in rows.Skip(page * PageSize).Take(PageSize))
        {
            var p = r.Plan;
            ImGui.TableNextRow(); ImGui.TableNextColumn();
            if (ImGui.Selectable($"{catalog.Name(p.Id)}##{p.RecipeId}", selected == p, ImGuiSelectableFlags.SpanAllColumns))
            { selected = p; batches = 1; Switch(2); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{catalog.Name(p.Id)}  × {p.Yield}  ·  Difficulty {p.Difficulty}  ·  Oldest price: {Age(r.Oldest)}");
            ImGui.TableNextColumn(); ImGui.TextColored(Soft, $"{p.Profession} {p.Level}");
            ImGui.TableNextColumn(); Amount(p.Difficulty.ToString(), Gold);
            ImGui.TableNextColumn(); Amount(r.Sale?.Estimate > 0 ? Gil(r.Sale.Estimate) : "-", Paper);
            ImGui.TableNextColumn(); Amount(Gil(r.Cost), Soft);
            ImGui.TableNextColumn(); Amount(Gil(r.Profit), r.Profit > 0 ? Mint : r.Profit < 0 ? Amber : Soft);
            ImGui.TableNextColumn(); Amount(r.Sale?.Daily.ToString("N2") ?? "-", Paper);
            ImGui.TableNextColumn(); Amount(Age(r.Oldest), r.Oldest < Market.Now - 86400000 ? Amber : Soft);
        }
        ImGui.EndTable();
    }
}
