using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using System.Numerics;

namespace CraftMarket;

record VendorPlace(uint Territory, uint Map, string Zone, Vector3 Position);
record Vendor(string Name, uint Price, bool Restricted, VendorPlace? Place);

sealed class VendorIndex
{
    public readonly Dictionary<uint, List<Vendor>> Offers = [];
    public readonly Dictionary<uint, uint> Prices = [];

    public VendorIndex(ExcelModule data, Lumina.GameData? game)
    {
        var shops = data.GetSheet<GilShop>().ToDictionary(s => s.RowId);
        var topics = data.GetSheet<TopicSelect>();
        var handlers = data.GetSheet<PreHandler>();
        var talks = data.GetSheet<CustomTalk>();
        var residents = data.GetSheet<ENpcResident>(Lumina.Data.Language.English);
        Dictionary<uint, Dictionary<uint, bool>> sellers = [];
        Dictionary<uint, string> names = [];
        foreach (var npc in data.GetSheet<ENpcBase>())
        {
            void Resolve(uint key, bool gated, int depth)
            {
                if (key == 0 || depth > 5) return;
                if (shops.ContainsKey(key))
                {
                    if (!sellers.TryGetValue(key, out var ids)) sellers[key] = ids = [];
                    ids[npc.RowId] = gated && ids.GetValueOrDefault(npc.RowId, true);
                    if (!names.ContainsKey(npc.RowId) && residents.TryGetRow(npc.RowId, out var row))
                        names[npc.RowId] = row.Singular.ExtractText();
                }
                else if (topics.TryGetRow(key, out var topic))
                {
                    foreach (var shop in topic.Shop) Resolve(shop.RowId, gated, depth + 1);
                }
                else if (handlers.TryGetRow(key, out var handler))
                    Resolve(handler.Target.RowId, gated || handler.UnlockQuest.RowId != 0, depth + 1);
                else if (talks.TryGetRow(key, out var talk))
                    foreach (var script in talk.Script)
                        if (shops.ContainsKey(script.ScriptArg)) Resolve(script.ScriptArg, true, depth + 1);
            }
            foreach (var entry in npc.ENpcData) Resolve(entry.RowId, false, 0);
        }

        var zones = data.GetSheet<TerritoryType>(Lumina.Data.Language.English);
        Dictionary<uint, List<VendorPlace>> places = [];
        void Locate(uint id, TerritoryType zone, uint map, Vector3 point)
        {
            if (map == 0 || zone.RowId <= 1 || zone.ContentFinderCondition.RowId != 0 || !names.ContainsKey(id)) return;
            var label = zone.PlaceName.Value.Name.ExtractText();
            if (label.Length == 0) return;
            if (!places.TryGetValue(id, out var list)) places[id] = list = [];
            if (!list.Any(l => l.Map == map && Vector3.DistanceSquared(l.Position, point) < 4))
                list.Add(new(zone.RowId, map, label, point));
        }
        foreach (var row in data.GetSheet<Level>())
            if (names.ContainsKey(row.Object.RowId) && zones.TryGetRow(row.Territory.RowId, out var zone))
                Locate(row.Object.RowId, zone, row.Map.RowId == 0 ? zone.Map.RowId : row.Map.RowId, new(row.X, row.Y, row.Z));

        if (game != null)
        {
            var located = places.Keys.ToHashSet();
            foreach (var zone in zones)
            {

                if (zone.Map.RowId == 0 || zone.ContentFinderCondition.RowId != 0 || zone.TerritoryIntendedUse.RowId > 2) continue;
                var bg = zone.Bg.ExtractText();
                var end = bg.IndexOf("/level/", StringComparison.Ordinal);
                if (end < 0) continue;
                foreach (var layerName in new[] { "planevent", "planner" })
                    try
                    {
                        var path = $"bg/{bg[..end]}/level/{layerName}.lgb";
                        var bytes = game.GetFile(path)?.Data;
                        if (bytes == null || bytes.Length < 16 || !bytes.AsSpan(12, 4).SequenceEqual("LGP1"u8)) continue;
                        var file = game.GetFile<LgbFile>(path);

                        if (file == null) continue;
                        foreach (var layer in file.Layers)
                            foreach (var obj in layer.InstanceObjects)
                            {
                                if (obj.AssetType != LayerEntryType.EventNPC) continue;
                                var npc = ((LayerCommon.ENPCInstanceObject)obj.Object).ParentData.ParentData.BaseId;
                                if (located.Contains(npc) || !names.ContainsKey(npc)) continue;
                                var v = obj.Transform.Translation;
                                Locate(npc, zone, zone.Map.RowId, new(v.X, v.Y, v.Z));
                            }
                    }
                    catch (Exception e) when (e is System.IO.IOException or ArgumentException or InvalidOperationException or IndexOutOfRangeException)
                    {

                        // Optional map layers may be unavailable after a game patch.
                    }
            }
        }

        foreach (var group in data.GetSubrowSheet<GilShopItem>())
            foreach (var g in group)
            {
                var id = g.Item.RowId;
                if (id == 0 || g.IsHQ || g.Item.Value.PriceMid == 0 || !shops.TryGetValue(g.RowId, out var shop)) continue;
                uint price = g.Item.Value.PriceMid;
                // A state value of 100 is used by ordinary shop inventory.
                var gated = shop.Quest.RowId != 0 || shop.FestivalId != 0 || g.StateRequired is not (0 or 100) || g.AchievementRequired.RowId != 0;
                foreach (var quest in g.QuestRequired) gated |= quest.RowId != 0;
                if (!Offers.TryGetValue(id, out var offers)) Offers[id] = offers = [];
                if (!sellers.TryGetValue(g.RowId, out var sellersHere)) continue;
                foreach (var (npc, condition) in sellersHere)
                {
                    var name = names.GetValueOrDefault(npc);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    bool restricted = gated || condition;
                    if (!restricted && places.ContainsKey(npc)) Prices[id] = price;
                    if (places.TryGetValue(npc, out var spots))
                        foreach (var spot in spots) offers.Add(new(name, price, restricted, spot));
                    else offers.Add(new(name, price, restricted, null));
                }
            }
        foreach (var (id, offers) in Offers)
            Offers[id] = offers.Distinct().OrderBy(v => v.Restricted).ThenBy(v => v.Place == null).ThenBy(v => v.Name).ToList();
    }
}
