using System.Net.Http;
using System.Text.Json;

namespace CraftMarket;

record Lot(int Quantity, int Unit, bool HQ, uint World, long Time = 0)
{
    public long Price(int fee) => ((long)Quantity * Unit * (100 + fee) + 99) / 100;
}
record Pick(long Cash, int Units, Lot[] Lots, int Shop = 0, bool Limited = false)
{
    public long Surplus(int need) => Units > need ? (long)((decimal)Cash * (Units - need) / Units) : 0;
}
record Depth(uint World, uint Item, long Upload, long Checked, Lot[] Offers, Lot[] Trades, int Total)
{
    public static long Median(IEnumerable<long> seq)
    {
        var a = seq.Order().ToArray();
        return a.Length == 0 ? 0 : (a[(a.Length - 1) / 2] + a[a.Length / 2]) / 2;
    }
    public (int Count, long Mid, long Trim, int Spread, long Last, string Confidence) Evidence(bool hq, int hours)
    {
        var trades = Trades.Where(t => t.HQ == hq).ToArray();
        var values = trades.Select(t => (long)t.Unit).Order().ToArray();
        long mid = Median(values), last = trades.Select(t => t.Time).DefaultIfEmpty().Max();
        int n = values.Length;
        int spread = n < 2 ? 0 : (int)Math.Min(int.MaxValue, (values[(n - 1) * 9 / 10] - values[(n - 1) / 10]) * 100 / Math.Max(1, mid));
        long trim = Median(values.Where(p => p * 2 >= mid && p <= 2 * mid));
        var confidence = n < 3 || last < Market.Now - hours * 3600000L || spread > 75 ? "Low" : n >= 10 && spread < 30 ? "High" : "Medium";
        return (n, mid, trim, spread, last, confidence);
    }

    // One listing can be taken only once. Keep the cheapest path to each quantity below target.
    public static Pick? Choose(IEnumerable<Lot> source, int need, int fee, int shop = 0)
    {
        if (need <= 0) return new(0, 0, []);
        var offers = source.OrderBy(l => l.Unit).ThenBy(l => l.Quantity).ToArray();
        if (shop == 0 && offers.Sum(l => (long)l.Quantity) < need) return null;
        Pick? best = shop > 0 ? new((long)need * shop, need, [], need) : null;
        Dictionary<int, PathNode> states = new() { { 0, new(0, null, null) } };
        int work = 0;
        foreach (var lot in offers)
        {
            long cost = lot.Price(fee);
            if (cost >= best?.Cash) continue;
            foreach (var (n, path) in states.ToArray())
            {
                if (++work > 120000)
                {
                    List<Lot> used = []; int count = 0; long sum = 0;
                    foreach (var l in offers) { used.Add(l); sum += l.Price(fee); count += l.Quantity; if (count >= need) break; }
                    if (count >= need && (best == null || sum < best.Cash)) best = new(sum, count, used.ToArray());
                    return best is null ? null : best with { Limited = true };
                }
                int units = n + lot.Quantity;
                long total = path.Cost + cost;
                if (total >= best?.Cash) continue;
                if (units < need)
                {
                    if (states.TryGetValue(units, out var prior) && prior.Cost <= total) continue;
                    states[units] = new(total, path, lot);
                    if (shop == 0) continue;
                }
                int npc = Math.Max(0, need - units);
                total += (long)npc * shop;
                if (total >= best?.Cash) continue;
                List<Lot> chosen = [lot];
                for (var p = path; p?.Lot != null; p = p.Parent) chosen.Add(p.Lot);
                best = new(total, units + npc, chosen.ToArray(), npc);
            }
        }
        return best;
    }
    record PathNode(long Cost, PathNode? Parent, Lot? Lot);
}

sealed partial class Market
{
    public async Task<Depth[]> Detail(uint world, uint[] ids, CancellationToken cancel)
    {
        if (ids.Length is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(ids));
        using var resp = await client.GetAsync($"https://universalis.app/api/v2/{world}/{string.Join(",", ids)}?listings=100&entries=80", cancel).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false));
        var root = json.RootElement;
        var entries = root.TryGetProperty("items", out var items) ? items.EnumerateObject().Select(x => x.Value).ToArray() : [root];
        return entries.Where(e => ids.Contains((uint)Number(e, "itemID"))).Select(e =>
        {
            Lot[] ReadLots(string field) => e.TryGetProperty(field, out var a) && a.ValueKind == JsonValueKind.Array ?
                a.EnumerateArray().Select(x => new Lot((int)Number(x, "quantity"), (int)Number(x, "pricePerUnit"),
                x.TryGetProperty("hq", out var quality) && quality.ValueKind == JsonValueKind.True, world, (long)Number(x, "timestamp") * 1000))
                .Where(x => x.Quantity is > 0 and <= 999999 && x.Unit is > 0 and <= 999999999).Take(100).ToArray() : [];
            return new Depth(world, (uint)Number(e, "itemID"), (long)Number(e, "lastUploadTime"), Now, ReadLots("listings"), ReadLots("recentHistory"), (int)Number(e, "listingsCount"));
        }).ToArray();
    }
}
