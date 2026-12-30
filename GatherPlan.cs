using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace CraftMarket;

// Targets are final inventory counts for GBR. Other contains missing units only.
sealed record GatherPlan(Dictionary<uint, int> Targets, Dictionary<uint, int> Other)
{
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
