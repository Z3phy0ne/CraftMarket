using CraftMarket;
using var game = new Lumina.GameData(args[0]);
var c = new Catalog(game.Excel);
Console.WriteLine($"{c.All.Count} plans, {c.Recipes.Count} items, {c.Worlds.Count} worlds");
foreach (var id in c.Names.Where(k=>k.Value is "Maple Log" or "Iron Ore" or "Wooden Loft" or "Fire Shard").Select(k=>k.Key))
{
    Console.WriteLine(c.Name(id)+" "+string.Join(", ",c.Sources.GetValueOrDefault(id) ?? []));
    foreach(var p in c.Recipes.GetValueOrDefault(id) ?? [])
        Console.WriteLine(p+" "+string.Join(", ",p.Parts.Select(x=>$"{c.Name(x.Id)} x{x.Count}")));
}
void Check(bool ok,string title) { if(!ok) throw new Exception(title); Console.WriteLine("OK "+title); }
var loft = c.All.First(p=>p.Id==24511);
Check(c.All.Count>8000 && loft.Parts.Length==5 && c.Tradable.Contains(2),"catalog");
var sample = loft with {Yield=3,Parts=[new(2,5)]};
var empty=new Sale(0,0,0,0,0);
Dictionary<uint,Quote> prices = new() { [sample.Id]=new(new(200,100,2,100,1),empty,10,10) };
Check(Result.Calculate(sample,prices,false,5).Profit==null,"missing price");
prices[2]=new(new(12,0,0,0,0),new(10,0,0,0,0),8,10);
Check(Result.Calculate(sample,prices,false,5) is {Profit:235,Cost:50,Oldest:8},"tax, batch, HQ ingredients, capped sale");
Check(Result.Calculate(sample,prices,true,5).Profit==null,"HQ isolated");
Console.WriteLine($"Unique results {c.All.Select(p=>p.Id).Distinct().Count()}");
if(args.Contains("--live"))
{
    using var market=new Market();
    var ids=c.All.Prepend(loft).SelectMany(p=>p.Parts.Select(m=>m.Id).Prepend(p.Id)).Where(c.Tradable.Contains).Distinct().Take(160).ToArray();
    var path=Path.Combine(AppContext.BaseDirectory,"fixture.json");
    await market.Scan(42,ids,path,[],(batch,n)=>Console.WriteLine($"{n} / {ids.Length}, {batch.Count} results"),default);
    var live=Market.Load(path);
    Check(live.Count>100 && live.ContainsKey(loft.Id),"Universalis + cache");
    Console.WriteLine(Result.Calculate(loft,live,false,5));
}
var basket=new Dictionary<Plan,int> { [sample]=2,[sample with {RecipeId=42}]=1 };
Check(ShoppingList.Missing(basket,new(){[2]=11}).Single()==new Part(2,4),"materials shared across crafts");
Check(!ShoppingList.Missing(basket,new(){[2]=19}).Any(),"surplus inventory");
Check(c.All.All(p=>p.Parts.All(x=>c.Names.ContainsKey(x.Id))),"no missing names");
Check(c.Sources[c.Names.First(x=>x.Value=="Iron Ore").Key].Any(x=>x.Contains("Western Thanalan")),"gathering");
Console.WriteLine($"All IDs {c.All.SelectMany(p=>p.Parts.Select(x=>x.Id).Prepend(p.Id)).Where(c.Tradable.Contains).Distinct().Count()}");

// Two crafts share an intermediate, a raw material and a non-gatherable ingredient.
var finalA = sample with { Id = 300, Parts = [new(100, 4), new(10, 4), new(11, 3)] };
var finalB = sample with { Id = 301, Parts = [new(100, 3), new(10, 2)] };
var middle = sample with { Id = 100, Yield = 3, Parts = [new(10, 2), new(11, 1)] };
Dictionary<uint,List<Plan>> recipes = new(){[100]=[middle]};
Dictionary<uint,int> stock = new(){[100]=1,[10]=5,[11]=2};
var combined=GatherPlan.Build(new Dictionary<Plan,int>{{finalA,1},{finalB,1}},stock,recipes,id=>id==10);
Check(combined.Targets.Single().Value==10 && combined.Other[11]==3,"shared intermediates, inventory and raw targets");
Check(stock[100]==1 && stock[10]==5,"inventory is not mutated");
var single=GatherPlan.Build(new Dictionary<Plan,int>{{finalA,2}},stock,recipes,id=>id==10);
Check(single.Targets[10]==14 && single.Other[11]==7,"craft count and rounded subrecipe yield");
void CheckClipboard(GatherPlan plan, string name)
{
    var text = plan.ToClipboardText(name) ?? throw new Exception("No clipboard data");
    using var buffer = new MemoryStream(Convert.FromBase64String(text));
    using var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionMode.Decompress);
    Check(gzip.ReadByte() == 6, "Auto-Gather format version");
    using var json = System.Text.Json.JsonDocument.Parse(gzip);
    var root = json.RootElement;
    var ids = root.GetProperty("ItemIds").EnumerateArray().Select(i => i.GetUInt32()).ToArray();
    Check(ids.SequenceEqual(plan.Targets.Keys) && ids.All(id =>
        root.GetProperty("Quantities").GetProperty(id.ToString()).GetInt32() == plan.Targets[id] &&
        root.GetProperty("EnabledItems").GetProperty(id.ToString()).GetBoolean()), "clipboard IDs and targets");
    Check(root.GetProperty("Name").GetString() == name && !root.GetProperty("Enabled").GetBoolean()
        && root.GetProperty("PrefferedLocations").ValueKind == System.Text.Json.JsonValueKind.Object,
        "clipboard metadata");
}
CheckClipboard(combined, "C&M - Shopping list");
var enough=GatherPlan.Build(new Dictionary<Plan,int>{{finalA,1}},new Dictionary<uint,int>{{100,4},{10,4},{11,3}},recipes,id=>id==10);
Check(enough.ToClipboardText("test")==null && enough.Other.Count==0,"fully stocked skips clipboard");
var cycle=GatherPlan.Build(new Dictionary<Plan,int>{{finalA,1}},new Dictionary<uint,int>(),new Dictionary<uint,List<Plan>>{[100]=[middle with {Parts=[new(100,1)],Yield=1}]},id=>false);
Check(cycle.Other[100]==4,"cycle guard");
var wood=GatherPlan.Build(new Dictionary<Plan,int>{{loft,1}},new Dictionary<uint,int>(),c.Recipes,c.GatheringItems.Contains);
Console.WriteLine("Wooden Loft: "+string.Join(", ",wood.Targets.Select(x=>$"{c.Name(x.Key)} x{x.Value}")));
Console.WriteLine("Other: "+string.Join(", ",wood.Other.Select(x=>$"{c.Name(x.Key)} x{x.Value}")));
Check(wood.Targets.Keys.Any(id=>c.Name(id)=="Rosewood Log") && wood.Targets.Keys.Any(id=>c.Name(id)=="Mythril Ore"),"Wooden Loft material tree");
CheckClipboard(wood,"C&M - Wooden Loft");
var samplePath = Array.IndexOf(args, "--export-sample");
if (samplePath >= 0)
    File.WriteAllText(args[samplePath+1],wood.ToClipboardText("C&M - Wooden Loft"));
foreach (var p in c.All)
{
    var exported=GatherPlan.Build(new Dictionary<Plan,int>{{p,1}},new Dictionary<uint,int>(),c.Recipes,c.GatheringItems.Contains);
    if(exported.Targets.Any(t=>t.Value<=0 || !c.GatheringItems.Contains(t.Key))) throw new Exception("Invalid target");
}
Console.WriteLine($"OK {c.All.Count} recipe trees");
