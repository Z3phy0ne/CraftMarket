using System.IO;
using System.Text.Json;


namespace CraftMarket;

record Filter(string Text = "", int Job = 0, int Sort = 0, int Minimum = 1000, int Budget = 0, float Demand = .1f,
    bool HQ = false, bool Levels = false, bool Fresh = false, bool NPC = true, bool Gather = true, int Fee = 5);
record Rule(Route? Source = null, uint Recipe = 0, int Reserve = 0, bool Hq = false);
record Order(uint Recipe, int Count, uint Item);
record Project(Order[] Orders, bool HQ, Dictionary<uint, Rule> Rules, Dictionary<uint, int> Stock, long Saved,
    bool Vendors = true, bool Gather = true, bool Allocate = false);
record Gear(string Name = "Default", int Craft = 0, int Control = 0, int CP = 0, bool Specialist = false, long Time = 0);
record Step(uint Recipe, int Count, int Done, int Initial, int HQ = 0, int Keep = 0)
{
    public static string Artisan(IEnumerable<Step> steps) => JsonSerializer.Serialize(new
    {
        Name = "Craft & Market",
        Recipes = steps.Where(x => x.Done < x.Count).Select(x => new { ID = x.Recipe, Quantity = x.Count - x.Done, ListItemOptions = new { } }).ToArray()
    });
}
record Tick(long Time, uint World, uint Item, bool HQ, long Listing, long Sale, double Daily, long? Cost, uint Recipe, string Basis);
record Watch(string Name, uint World, uint Id, bool HQ, int Type, int Limit, int Count, Project? Plan, bool Fired = false, long Last = 0);
record Notice(long Time, string Text, Watch Watch, bool Pending);
record Trade(long At, int Units, int Price, int Fee, bool HQ)
{
    public long Net => (long)Units * Price - Fee;
}
record Purchase(string Item, int Qty, int Unit, int Fee)
{
    public long Total => (long)Qty * Unit + Fee;
}
sealed class Batch
{
    public Guid Id = Guid.NewGuid();
    public long Start = Market.Now, Listed = Market.Now;
    public uint Recipe;
    public int Units, PlannedSeconds, SellFee, HqUnits;
    public long Expected, EstimatedCost, EstimatedCash, NonCash, Surplus, NQPrice, HQPrice;
    public List<Trade> Sales = [];
    public List<Purchase> Purchases = [];
    public int[] Seconds = new int[4], Forecast = new int[4];
    public int Sold => Sales.Sum(t => t.Units);
    public int Left => Units - Sold;
    public long Cash => Purchases.Sum(p => p.Total);
    public long Cost => Math.Max(0, Cash + NonCash - Surplus);
    public long Revenue => Sales.Sum(t => t.Net);
    public long Allocated(int n) => (long)((decimal)Cost * n / Units);
    public long Profit => Revenue - Allocated(Sold);
    public long ProfitSince(long at) => Profit - (Sales.Where(x => x.At < at).Sum(t => t.Net) - Allocated(Sales.Where(x => x.At < at).Sum(t => t.Units)));
    public long? Payback()
    {
        long sum = 0;
        foreach (var t in Sales.OrderBy(t => t.At)) if ((sum += t.Net) >= Cash) return t.At;
        return null;
    }
    public bool Valid() => Id != Guid.Empty && Units is > 0 and <= 999999 && HqUnits >= 0 && HqUnits <= Units &&
        Start > 0 && Listed >= Start && NonCash >= 0 && Surplus >= 0 &&
        Seconds.Length == 4 && Forecast.Length == 4 && Seconds.All(x => x is >= 0 and <= 10000000) &&
        Sales.Count <= 5000 && Purchases.Count <= 5000 &&
        Sales.All(t => t.At >= Listed && t.Units is > 0 and <= 999999 && t.Price >= 0 && t.Fee >= 0 && t.Net >= 0) &&
        Sales.Where(t => t.HQ).Sum(t => (long)t.Units) <= HqUnits && Sales.Where(t => !t.HQ).Sum(t => (long)t.Units) <= Units - HqUnits &&
        Purchases.All(p => p.Qty is > 0 and <= 999999 && p.Unit is >= 0 and <= 999999999 && p.Fee >= 0 && p.Item.Length <= 120);
}
sealed class WorkshopState
{
    public int Schema = 1;
    public Filter Filters = new();
    public Dictionary<string, Filter> Presets = [];
    public Dictionary<string, Project> Library = [];
    public Project? Current;
    public Dictionary<uint, Rule> Rules = [], Local = [];
    public Dictionary<uint, bool> Favorites = [];
    public HashSet<string> Exclude = [], Books = [];
    public Gear[] Gear = Enumerable.Range(0, 8).Select(_ => new Gear()).ToArray();
    public Dictionary<string, Gear> Sets = [];
    public int CraftBonus, ControlBonus, HQChance = 100, BuyFee, Drop = 10, Rise = 10, TargetProfit = 1000, SaleHours = 72, InputHours = 24;
    public int Minutes = 30, Capital = 100000, CraftSeconds = 45, TravelMinutes = 2, ShopMinutes = 2, GatherSeconds = 8, Share = 25, Days = 7, Waste = 10000;
    public int Mode, Volatility, StockLimit = 100, Retention = 30;
    public bool UseStock, Ready, Unknown, LimitDemand = true, Personal = true;
    public HashSet<int> OffJobs = [];
    public List<Tick> History = [];
    public Dictionary<long, string> Marks = [];
    public HashSet<uint> Worlds = [], SkippedWorlds = [];
    public Dictionary<uint, int> Acquired = [];
    public int Visits = 2, TravelCost = 500, VisitMinutes = 5, Saving = 1000;
    public string First = "", Last = "";
    public HashSet<string> Skipped = [], Visited = [];
    public Dictionary<string, int> Fares = [];
    public List<Step> Queue = [];
    public bool Paused;
    public List<Batch> Journal = [];
    public List<Watch> Watches = [];
    public List<Notice> Notices = [];
    public int Interval = 30, Cooldown = 60;
    public bool Alerts, Quiet, QuietCombat = true;
    public long GoalStart = Market.Now;
    public int Goal = 500000, Reserve = 10000, ProductPct = 40, Horizon = 7;
    public int[] Evenings = [30, 30, 30, 30, 30, 60, 60];
    public int[] JobMasks = [255, 255, 255, 255, 255, 255, 255];

    public static readonly JsonSerializerOptions Json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true, MaxDepth = 20 };
    public static WorkshopState Load(string file, out string warning)
    {
        warning = "";
        foreach (var path in new[] { file, file + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var state = JsonSerializer.Deserialize<WorkshopState>(File.ReadAllText(path), Json);
                if (state is not { Schema: 1, Gear.Length: 8, Evenings.Length: 7, JobMasks.Length: 7 } || state.Journal.Any(b => !b.Valid()) || state.Filters.Job is < 0 or > 8 ||
                    state.Filters.Sort is < 0 or > 5 || state.Gear.Any(g => g == null) || state.Horizon is < 1 or > 7 ||
                    state.Mode is < 0 or > 3 || state.Queue.Any(x => x.Done < 0 || x.Done > x.Count || x.Count < 1) ||
                    state.Watches.Any(x => x.Type is < 0 or > 2) || state.CraftSeconds < 1 || state.GatherSeconds < 1 || state.Goal <= 0) throw new InvalidDataException();
                return state;
            }
            catch (Exception)
            {
                warning = "Could not read profile. Trying the backup.";
                if (path == file + ".bak" || !File.Exists(file + ".bak")) throw new InvalidDataException("Profile unreadable. Original files preserved.");
            }
        }
        return new();
    }
    public static void Save(string file, string json, bool preserve = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + "." + Guid.NewGuid() + ".tmp";
        File.WriteAllText(tmp, json);
        if (File.Exists(file) && !preserve) File.Replace(tmp, file, file + ".bak");
        else File.Move(tmp, file, true);
    }
}
