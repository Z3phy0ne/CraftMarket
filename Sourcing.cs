namespace CraftMarket;

enum Route { Vendor, Market, Craft, Gather, Unknown }

readonly record struct Choice(Route Route, long? Cost, long Oldest, Plan? Recipe = null);

sealed class Supplies
{
    public readonly Dictionary<(Route Route, uint Id), int> Lines = [];
    public readonly Dictionary<Plan, int> Crafts = [];
    public long? Cash = 0;
    public Dictionary<uint, Pick> Picks = [];
    public Dictionary<uint, int> Missing = [];
    public Dictionary<uint, int> Consumed = [];
    public Dictionary<uint, int> Extra = [];
    public long Waste;
    public long? Value = 0;
    public void Add(Route route, uint id, int amount)
    {
        var key = (route, id);
        Lines[key] = checked(Lines.GetValueOrDefault(key) + amount);
    }

    public GatherPlan Export(IReadOnlyDictionary<uint, int> owned)
    {
        Dictionary<uint, int> gather = [], other = [];
        foreach (var (key, count) in Lines)
            if (key.Route == Route.Gather)
                gather[key.Id] = checked(count + owned.GetValueOrDefault(key.Id));
            else
                other[key.Id] = checked(other.GetValueOrDefault(key.Id) + count);
        return new(gather, other);
    }
}

// One price snapshot per scan update. Never count the resale value of surplus output.
sealed class Sourcing(IReadOnlyDictionary<uint, Quote> market,
    IReadOnlyDictionary<uint, uint> vendors, IReadOnlyDictionary<uint, List<Plan>> recipes,
    IReadOnlySet<uint> gathering, bool useVendors, bool gather, Dictionary<uint, Rule>? rules = null, int fee = 0, Dictionary<uint, Depth>? depth = null)
{
    readonly Dictionary<(uint, int), Choice> memo = [];
    readonly HashSet<uint> path = [];
    readonly Dictionary<(uint, int), Pick> purchases = [];
    public IEnumerable<uint> HQItems => rules?.Where(p => p.Value.Hq).Select(p => p.Key) ?? [];
    static readonly Rule DefaultRule = new();
    public Rule RuleFor(uint id) => rules?.GetValueOrDefault(id) ?? DefaultRule;
    public long Unit(uint id)
    {
        var q = market.GetValueOrDefault(id);
        var price = RuleFor(id).Hq ? q?.Hq.Listing : q?.Buy;
        return ((price ?? 0) * (100 + fee) + 99) / 100;
    }

    public Choice Make(Plan plan, int crafts = 1)
    {
        if (!path.Add(plan.Id)) return new(Route.Unknown, null, 0);
        try
        {
            long cost = 0, oldest = long.MaxValue;
            foreach (var part in plan.Parts)
            {
                var choice = Best(part.Id, checked(part.Count * crafts));
                if (choice.Cost == null) return new(Route.Craft, null, 0, plan);
                cost = checked(cost + choice.Cost.Value);
                oldest = Math.Min(oldest, choice.Oldest);
            }
            return new(Route.Craft, cost, oldest, plan);
        }
        finally { path.Remove(plan.Id); }
    }

    public Choice Best(uint id, int count)
    {
        if (memo.TryGetValue((id, count), out var cached)) return cached;
        var q = market.GetValueOrDefault(id);
        var rule = RuleFor(id);
        var locked = rule.Source;
        bool collect = (locked == Route.Gather || locked == null && gather) && gathering.Contains(id) && !rule.Hq;
        bool shop = (locked == Route.Vendor || locked == null && useVendors) && !rule.Hq;
        var npc = shop ? (int)vendors.GetValueOrDefault(id) : 0;
        var price = Unit(id);
        Choice best = new(Route.Unknown, null, 0);
        if (collect) best = new(Route.Gather, price > 0 ? price * count : null, q?.Uploaded ?? 0);
        if (!collect && (locked is null or Route.Market))
        {
            if (depth != null && depth.TryGetValue(id, out var d))
            {
                var pick = Depth.Choose(d.Offers.Where(l => !rule.Hq || l.HQ), count, fee, npc);
                if (pick != null)
                {
                    if (pick.Lots.Length > 0) purchases[(id, count)] = pick;
                    best = pick.Lots.Length > 0 ? new(Route.Market, pick.Cash, d.Upload) : new(Route.Vendor, pick.Cash, long.MaxValue);
                }
            }
            else if (price > 0) best = new(Route.Market, price * count, q!.Uploaded);
        }
        if (npc > 0 && (best.Cost == null || (long)npc * count <= best.Cost))
            best = new(Route.Vendor, (long)npc * count, long.MaxValue);
        if (path.Contains(id)) return best;
        if (!rule.Hq && (locked is null or Route.Craft) && recipes.TryGetValue(id, out var variants))
        {
            foreach (var recipe in variants)
            {
                if (rule.Recipe != 0 && rule.Recipe != recipe.RecipeId) continue;
                var batches = checked((count + recipe.Yield - 1) / recipe.Yield);
                var candidate = Make(recipe, batches);
                if (candidate.Cost != null && (best.Cost == null || candidate.Cost < best.Cost) ||
                    candidate.Cost == null && best.Cost == null && !collect &&
                    (best.Recipe == null || recipe.Difficulty < best.Recipe.Difficulty))
                    best = candidate;
            }
        }
        memo[(id, count)] = best;
        return best;
    }

    public Supplies Prepare(IReadOnlyDictionary<Plan, int> orders, IReadOnlyDictionary<uint, int> owned)
    {
        Supplies result = new();
        // Expand in dependency order so all parents contribute before a shared child is priced.
        var demand = new Dictionary<uint, int>();
        var sorted = new List<uint>();
        var seen = new HashSet<uint>();
        void Visit(uint id)
        {
            if (!seen.Add(id)) return;
            if (recipes.TryGetValue(id, out var variants))
                foreach (var sub in variants)
                    foreach (var part in sub.Parts) Visit(part.Id);
            sorted.Add(id);
        }
        foreach (var (plan, count) in orders)
            foreach (var part in plan.Parts)
            {
                Visit(part.Id);
                demand[part.Id] = checked(demand.GetValueOrDefault(part.Id) + part.Count * count);
            }
        sorted.Reverse();
        HashSet<uint> done = [];
        foreach (var id in sorted)
        {
            done.Add(id);
            if (!demand.TryGetValue(id, out int quantity)) continue;
            int used = Math.Min(quantity, Math.Max(0, owned.GetValueOrDefault(id) - RuleFor(id).Reserve));
            if (used > 0)
            {
                result.Consumed[id] = used;
                var unit = Unit(id);
                var replace = Best(id, used).Cost;
                result.Value += unit > 0 ? Math.Min(unit * used, replace ?? long.MaxValue) : replace;
            }
            int missing = quantity - used;
            if (missing == 0) continue;
            var option = Best(id, missing);
            if (option.Recipe is { } sub && !sub.Parts.Any(p => done.Contains(p.Id)))
            {
                int times = checked((missing + sub.Yield - 1) / sub.Yield);
                result.Crafts[sub] = times;
                if (times * sub.Yield > missing) result.Extra[id] = times * sub.Yield - missing;
                foreach (var part in sub.Parts) demand[part.Id] = checked(demand.GetValueOrDefault(part.Id) + part.Count * times);
                continue;
            }
            var route = option.Recipe == null ? option.Route : Route.Unknown;
            if (route == Route.Market && purchases.TryGetValue((id, missing), out var pick))
            {
                result.Picks[id] = pick;
                if (pick.Shop > 0) result.Add(Route.Vendor, id, pick.Shop);
                if (pick.Units > missing) result.Extra[id] = pick.Units - missing;
                result.Waste += pick.Surplus(missing);
                result.Add(route, id, pick.Units - pick.Shop);
                result.Value += pick.Cash - pick.Surplus(missing);
            }
            else
            {
                result.Add(route, id, missing);
                result.Value += option.Cost;
            }
            if (route == Route.Unknown)
            {
                result.Missing[id] = missing;
                result.Cash = null;
                result.Value = null;
            }
            else if (route != Route.Gather) result.Cash += option.Cost;
        }
        return result;
    }

    public static IEnumerable<uint> Dependencies(IEnumerable<Plan> plans, IReadOnlyDictionary<uint, List<Plan>> recipes)
    {
        HashSet<uint> seen = [], ids = [];
        void Visit(Plan p)
        {
            if (!seen.Add(p.RecipeId)) return;
            ids.Add(p.Id);
            foreach (var part in p.Parts)
            {
                ids.Add(part.Id);
                if (recipes.TryGetValue(part.Id, out var variants))
                    foreach (var sub in variants) Visit(sub);
            }
        }
        foreach (var plan in plans) Visit(plan);
        return ids;
    }
}
