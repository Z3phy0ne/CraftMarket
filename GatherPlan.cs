using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace CraftMarket;

// Targets are final inventory counts for GBR. Other contains missing units only.
sealed record GatherPlan(Dictionary<uint, int> Targets, Dictionary<uint, int> Other)
{
    internal static GatherPlan Build(
        IReadOnlyDictionary<Plan, int> crafts,
        IReadOnlyDictionary<uint, int> inventory,
        IReadOnlyDictionary<uint, List<Plan>> recipes,
        Func<uint, bool> canGather)
    {
        Dictionary<uint, int> stock = new(inventory);
        Dictionary<uint, int> raw = [], other = [];
        HashSet<uint> path = [];

        void Require(uint id, int quantity)
        {
            checked
            {
                if (canGather(id))
                {
                    raw[id] = raw.GetValueOrDefault(id) + quantity;
                    return;
                }

                // Consume existing intermediates and extra pieces from earlier batches once.
                int available = stock.GetValueOrDefault(id);
                int missing = quantity - Math.Min(quantity, available);
                stock[id] = Math.Max(0, available - quantity);
                if (missing == 0) return;

                if (!recipes.TryGetValue(id, out var options) || options.Count == 0 || !path.Add(id))
                {
                    other[id] = other.GetValueOrDefault(id) + missing;
                    return;
                }
                var sub = options.OrderBy(x => x.Difficulty).ThenBy(x => x.RecipeId).First();
                int batches = (missing + sub.Yield - 1) / sub.Yield;
                stock[id] += batches * sub.Yield - missing;
                foreach (var part in sub.Parts) Require(part.Id, batches * part.Count);
                path.Remove(id);
            }
        }

        foreach (var (plan, count) in crafts)
        {
            path.Add(plan.Id);
            foreach (var part in plan.Parts) Require(part.Id, checked(part.Count * count));
            path.Remove(plan.Id);
        }
        foreach (var (id, total) in raw)
            if (inventory.GetValueOrDefault(id) >= total) raw.Remove(id);
        return new(raw, other);
    }

    // AutoGatherList.Config v6: version byte and UTF-8 JSON, then gzip and Base64.
    public string? ToClipboardText(string name)
    {
        if (Targets.Count == 0) return null;
        if (Targets.Values.Any(count => count is < 1 or > 999999)) throw new OverflowException();

        var list = new
        {
            ItemIds = Targets.Keys.ToArray(),
            Quantities = Targets,
            PrefferedLocations = new Dictionary<uint, uint>(), // Spelling required by GatherBuddy.
            EnabledItems = Targets.Keys.ToDictionary(id => id, _ => true),
            Name = name,
            Description = "Craft & Market",
            FolderPath = "",
            Order = 0,
            Enabled = false,
            Fallback = false,
            RemoveCompletedItems = false
        };
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.WriteByte(6);
            JsonSerializer.Serialize(gzip, list);
        }
        return Convert.ToBase64String(buffer.ToArray());
    }
}
