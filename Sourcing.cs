namespace CraftMarket;

enum Route { Vendor, Market, Craft, Gather, Unknown }

readonly record struct Choice(Route Route, long? Cost, long Oldest, Plan? Recipe = null);

sealed class Supplies
{
    public readonly Dictionary<(Route Route, uint Id), int> Lines = [];
    public readonly Dictionary<Plan, int> Crafts = [];
    public long? Cash = 0;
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
                other[key.Id] = count;
        return new(gather, other);
    }
}

// One price snapshot per scan update. Never count the resale value of surplus output.
sealed class Sourcing(IReadOnlyDictionary<uint, Quote> market,
    IReadOnlyDictionary<uint, uint> vendors, IReadOnlyDictionary<uint, List<Plan>> recipes,
    IReadOnlySet<uint> gathering, bool useVendors, bool gather)
{
    readonly Dictionary<(uint, int), Choice> memo = [];
    readonly HashSet<uint> path = [];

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
        bool collect = gather && gathering.Contains(id);
        var best = q?.Buy > 0
            ? new Choice(collect ? Route.Gather : Route.Market, checked(q.Buy * count), q.Uploaded)
            : new Choice(collect ? Route.Gather : Route.Unknown, null, 0);
        if (useVendors && vendors.TryGetValue(id, out var price) && price > 0 &&
            (best.Cost == null || price * (long)count <= best.Cost))
            best = new(Route.Vendor, price * (long)count, long.MaxValue);
        if (path.Contains(id)) return best;
        if (recipes.TryGetValue(id, out var variants))
        {
            foreach (var recipe in variants)
            {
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
        Dictionary<uint, int> stock = new(owned);
        HashSet<uint> active = [];
        void Need(uint id, int quantity)
        {
            var available = stock.GetValueOrDefault(id);
            stock[id] = Math.Max(0, available - quantity);
            int missing = quantity - available;
            if (missing <= 0) return;
            var option = Best(id, missing);
            if (option.Recipe is { } sub && active.Add(id))
            {
                var times = checked((missing + sub.Yield - 1) / sub.Yield);
                stock[id] = checked(times * sub.Yield - missing);
                result.Crafts[sub] = checked(result.Crafts.GetValueOrDefault(sub) + times);
                foreach (var part in sub.Parts) Need(part.Id, checked(part.Count * times));
                active.Remove(id);
                return;
            }
            var route = option.Recipe == null ? option.Route : Route.Unknown;
            result.Add(route, id, missing);
            if (route == Route.Unknown) result.Cash = null;
            else if (route != Route.Gather) result.Cash += option.Cost;
        }

        Dictionary<uint, int> direct = [];
        foreach (var (plan, count) in orders)
            foreach (var part in plan.Parts)
                direct[part.Id] = checked(direct.GetValueOrDefault(part.Id) + part.Count * count);
        foreach (var (id, count) in direct) Need(id, count);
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
