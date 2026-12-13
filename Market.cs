using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.IO;

namespace CraftMarket;

record Sale(long Listing, double Average, double Daily, long Last, long When)
{
    // Do not assume the cheapest listing will sell at a price above historical sales.
    public long Estimate => Average > 0 ? (Listing > 0 ? Math.Min(Listing, (long)Average) : (long)Average) : 0;
}
record Quote(Sale Nq, Sale Hq, long Uploaded, long Checked)
{
    public long Buy => Nq.Listing == 0 ? Hq.Listing : Hq.Listing == 0 ? Nq.Listing : Math.Min(Nq.Listing, Hq.Listing);
}
record Result(Plan Plan, Sale? Sale, long? Cost, long? Profit, long Oldest)
{
    public static Result Calculate(Plan plan, Dictionary<uint, Quote> prices, bool hq, int fee)
    {
        var item = prices.GetValueOrDefault(plan.Id);
        var sale = hq ? item?.Hq : item?.Nq;
        long age = item?.Uploaded ?? 0;
        long? cost = 0;
        foreach (var part in plan.Parts)
        {
            var q = prices.GetValueOrDefault(part.Id);
            if (q is null || q.Buy == 0) { cost = null; age = 0; break; }
            cost += q.Buy * part.Count;
            age = Math.Min(age, q.Uploaded);
        }
        long? profit = sale?.Estimate > 0 ? sale.Estimate * plan.Yield * (100 - fee) / 100 - cost : null;
        return new(plan, sale, cost, profit, age);
    }
}

sealed class Market : IDisposable
{
    readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(25) };
    public Market() => client.DefaultRequestHeaders.UserAgent.ParseAdd("CraftMarket-Dalamud/1.0");
    public void Dispose() => client.Dispose();
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static double Number(JsonElement e, params string[] path)
    {
        foreach (var key in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out e)) return 0;
        return e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0;
    }
    static Sale Read(JsonElement e) => new(
        (long)Number(e, "minListing", "world", "price"), Number(e, "averageSalePrice", "world", "price"),
        Number(e, "dailySaleVelocity", "world", "quantity"), (long)Number(e, "recentPurchase", "world", "price"),
        (long)Number(e, "recentPurchase", "world", "timestamp"));

    public async Task<Dictionary<uint, Quote>> Fetch(uint world, uint[] ids, CancellationToken token)
    {
        var url = $"https://universalis.app/api/v2/aggregated/{world}/{string.Join(",", ids)}";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await client.GetAsync(url, token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 2)
                {
                    await Task.Delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
                var results = new Dictionary<uint, Quote>();
                foreach (var e in json.RootElement.GetProperty("results").EnumerateArray())
                {
                    long uploaded = 0;
                    if (e.TryGetProperty("worldUploadTimes", out var times) && times.ValueKind == JsonValueKind.Array)
                        foreach (var t in times.EnumerateArray())
                            if (Number(t, "worldId") == world) uploaded = (long)Number(t, "timestamp");
                    results[e.GetProperty("itemId").GetUInt32()] = new(Read(e.GetProperty("nq")), Read(e.GetProperty("hq")), uploaded, Now);
                }
                return results;
            }
            catch (Exception e) when (attempt < 2 && !token.IsCancellationRequested &&
                (e is TaskCanceledException || e is HttpRequestException h && (h.StatusCode == null || (int)h.StatusCode >= 500)))
            {
                await Task.Delay(1500 * (attempt + 1), token).ConfigureAwait(false);
            }
        }
    }

    public static Dictionary<uint, Quote> Load(string path)
    {
        if (!File.Exists(path)) return [];
        var data = JsonSerializer.Deserialize<Dictionary<uint, Quote>>(File.ReadAllText(path)) ?? [];
        return data.Where(x => x.Value is { Nq: not null, Hq: not null } && Now - x.Value.Checked < 86400000).ToDictionary();
    }

    public async Task Scan(uint world, uint[] ids, string path, Dictionary<uint, Quote> cache,
        Action<Dictionary<uint, Quote>, int> publish, CancellationToken token)
    {
        int done = 0;
        try
        {
            foreach (var batch in ids.Chunk(80))
            {
                if (done > 0) await Task.Delay(500, token).ConfigureAwait(false);
                var result = await Fetch(world, batch, token).ConfigureAwait(false);
                foreach (var id in batch) cache.Remove(id);
                foreach (var pair in result) cache[pair.Key] = pair.Value;
                done += batch.Length;
                publish(result, done);
            }
        }
        finally
        {
            if (done > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + "." + Guid.NewGuid() + ".tmp";
                await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(cache), CancellationToken.None).ConfigureAwait(false);
                File.Move(tmp, path, true);
            }
        }
    }
}
