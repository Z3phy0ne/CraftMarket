using CraftMarket;
using var game = new Lumina.GameData(args[0]);
var c = new Catalog(game.Excel,game);
Console.WriteLine($"NPC items {c.Vendors.Offers.Count} eligible {c.Vendors.Prices.Count}, mapped {c.Vendors.Offers.Count(x=>x.Value.Any(v=>v.Place!=null))}");
var ore=c.Names.First(x=>x.Value=="Iron Ore").Key;
var soem=c.Vendors.Offers[ore].First(v=>v.Name=="Soemrwyb");
Check(soem.Place?.Territory==128 && c.Vendors.Prices[ore]==18, "Iron Ore vendor and map");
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
Sourcing PricesOnly(Dictionary<uint,Quote> boardPrices)=>new(boardPrices,new Dictionary<uint,uint>(),new Dictionary<uint,List<Plan>>(),new HashSet<uint>(),false,false);
Check(Result.Calculate(sample,prices,false,5,PricesOnly(prices)).Profit==null,"missing price");
prices[2]=new(new(12,0,0,0,0),new(10,0,0,0,0),8,10);
Check(Result.Calculate(sample,prices,false,5,PricesOnly(prices)) is {Profit:235,Cost:50,Oldest:8},"tax, batch, HQ ingredients, capped sale");
Check(Result.Calculate(sample,prices,true,5,PricesOnly(prices)).Profit==null,"HQ isolated");
Console.WriteLine($"Unique results {c.All.Select(p=>p.Id).Distinct().Count()}");
if(args.Contains("--live"))
{
    using var market=new Market();
    var ids=c.All.Prepend(loft).SelectMany(p=>p.Parts.Select(m=>m.Id).Prepend(p.Id)).Where(c.Tradable.Contains).Distinct().Take(160).ToArray();
    var path=Path.Combine(AppContext.BaseDirectory,"fixture.json");
    await market.Scan(42,ids,path,[],(batch,n)=>Console.WriteLine($"{n} / {ids.Length}, {batch.Count} results"),default);
    var live=Market.Load(path);
    Check(live.Count>100 && live.ContainsKey(loft.Id),"Universalis + cache");
    Console.WriteLine(Result.Calculate(loft,live,false,5,new Sourcing(live,c.Vendors.Prices,c.Recipes,c.GatheringItems,true,true)));
}
var basket=new Dictionary<Plan,int> { [sample]=2,[sample with {RecipeId=42}]=1 };
var plain=PricesOnly(prices);
Check(plain.Prepare(basket,new Dictionary<uint,int>{{2,11}}).Lines.Single().Value==4,"materials shared across crafts");
Check(plain.Prepare(basket,new Dictionary<uint,int>{{2,19}}).Lines.Count==0,"surplus inventory");
Check(c.All.All(p=>p.Parts.All(x=>c.Names.ContainsKey(x.Id))),"no missing names");
Check(c.Sources[c.Names.First(x=>x.Value=="Iron Ore").Key].Any(x=>x.Contains("Western Thanalan")),"gathering");
Console.WriteLine($"All IDs {c.All.SelectMany(p=>p.Parts.Select(x=>x.Id).Prepend(p.Id)).Where(c.Tradable.Contains).Distinct().Count()}");

// Two crafts share an intermediate, a raw material and a non-gatherable ingredient.
var finalA = sample with { Id = 300, Parts = [new(100, 4), new(10, 4), new(11, 3)] };
var finalB = sample with { RecipeId=102, Id = 301, Parts = [new(100, 3), new(10, 2)] };
var middle = sample with { RecipeId=101, Id = 100, Yield = 3, Parts = [new(10, 2), new(11, 1)] };
Dictionary<uint,List<Plan>> recipes = new(){[100]=[middle]};
Dictionary<uint,int> stock = new(){[100]=1,[10]=5,[11]=2};
var bare=new Sourcing(new Dictionary<uint,Quote>(),new Dictionary<uint,uint>(),recipes,new HashSet<uint>{10},true,true);
var combined=bare.Prepare(new Dictionary<Plan,int>{{finalA,1},{finalB,1}},stock).Export(stock);
Check(combined.Targets.Single().Value==10 && combined.Other[11]==3,"shared intermediates, inventory and raw targets");
Check(stock[100]==1 && stock[10]==5,"inventory is not mutated");
var single=bare.Prepare(new Dictionary<Plan,int>{{finalA,2}},stock).Export(stock);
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
Dictionary<uint,int> ample = new(){{100,4},{10,4},{11,3}};
var enough=bare.Prepare(new Dictionary<Plan,int>{{finalA,1}},ample).Export(ample);
Check(enough.ToClipboardText("test")==null && enough.Other.Count==0,"fully stocked skips clipboard");
var cyclic=new Sourcing(new Dictionary<uint,Quote>(),new Dictionary<uint,uint>(),new Dictionary<uint,List<Plan>>{[100]=[middle with {Parts=[new(100,1)],Yield=1}]},new HashSet<uint>(),true,true);
Dictionary<uint,int> none = [];
var cycle=cyclic.Prepare(new Dictionary<Plan,int>{{finalA,1}},none).Export(none);
Check(cycle.Other[100]==4,"cycle guard");
var npcOnly=new Sourcing(new Dictionary<uint,Quote>(),c.Vendors.Prices,c.Recipes,c.GatheringItems,true,true);
var wood=npcOnly.Prepare(new Dictionary<Plan,int>{{loft,1}},none).Export(none);
Console.WriteLine("Wooden Loft: "+string.Join(", ",wood.Targets.Select(x=>$"{c.Name(x.Key)} x{x.Value}")));
Console.WriteLine("Other: "+string.Join(", ",wood.Other.Select(x=>$"{c.Name(x.Key)} x{x.Value}")));
Check(wood.Targets.Keys.Any(id=>c.Name(id)=="Rosewood Log") && wood.Targets.Keys.Any(id=>c.Name(id)=="Mythril Ore"),"Wooden Loft material tree");
CheckClipboard(wood,"C&M - Wooden Loft");
var samplePath = Array.IndexOf(args, "--export-sample");
if (samplePath >= 0)
    File.WriteAllText(args[samplePath+1],wood.ToClipboardText("C&M - Wooden Loft"));
foreach (var p in c.All)
{
    var exported=npcOnly.Prepare(new Dictionary<Plan,int>{{p,1}},none).Export(none);
    if(exported.Targets.Any(t=>t.Value<=0 || !c.GatheringItems.Contains(t.Key))) throw new Exception("Invalid target");
}
Console.WriteLine($"OK {c.All.Count} recipe trees");
Dictionary<uint,uint> shops = new(){[10]=18,[11]=4,[100]=68};
Dictionary<uint,Quote> board = new(){[10]=new(new(150,0,0,0,0),empty,4,0),[100]=new(new(500,0,0,0,0),empty,6,0)};
var strategy=new Sourcing(board,shops,recipes,new HashSet<uint>{10},true,true);
Check(strategy.Best(10,3) is { Route:Route.Vendor, Cost:54 },"NPC undercuts market");
Check(strategy.Best(100,2) is { Route:Route.Craft, Cost:40 },"make from cheaper NPC ingredients");
var needs=strategy.Prepare(new Dictionary<Plan,int>{{finalA,1}},stock);
Check(needs.Cash==26 && needs.Lines[(Route.Vendor,10)]==1 && needs.Lines[(Route.Vendor,11)]==2 && needs.Export(stock).Targets.Count==0,"no vendor inputs exported");
var sales = new Dictionary<uint,Quote>{{finalA.Id,new(new(150,120,1,1,1),empty,8,0)}};
Check(Result.Calculate(finalA,sales,false,5,strategy) is {Cost:164,Profit:178,Oldest:8},"NPC and subcrafts in profit and freshness");
Check(Sourcing.Dependencies([finalA with {Parts=[new(100,1)]}],recipes).Contains(10u),"price scan includes nested materials");
var alt=new Sourcing(board,shops,recipes,new HashSet<uint>{10},false,true);
Check(alt.Best(10,3) is {Route:Route.Gather,Cost:450},"gather at replacement cost");
Check(alt.Best(100,1) is {Route:Route.Market,Cost:500},"unknown recipe cost does not beat market");
var cheap=new Sourcing(new Dictionary<uint,Quote>{[10]=new(new(2,0,0,0,0),empty,6,0)},shops,recipes,new HashSet<uint>{10},true,false);
Check(cheap.Best(10,3) is {Route:Route.Market,Cost:6},"market undercuts NPC");
var real=new Sourcing(prices,c.Vendors.Prices,c.Recipes,c.GatheringItems,true,true);
var clock=System.Diagnostics.Stopwatch.StartNew();
foreach(var plan in c.All) real.Make(plan);
Console.WriteLine($"all priced in {clock.ElapsedMilliseconds}ms");
var order=real.Prepare(new Dictionary<Plan,int>{{loft,1}},new Dictionary<uint,int>());
Console.WriteLine(string.Join(", ",order.Lines.Select(x=>$"{x.Key.Route} {c.Name(x.Key.Id)} ×{x.Value}")));
var testLots=new[]{new Lot(99,100,false,42),new Lot(6,130,false,42)};
Check(Depth.Choose(testLots,6,0)?.Cash==780,"whole stacks beat cheapest unit");
Check(Depth.Choose(testLots,7,5)?.Cash==10395,"stack fee");
Check(Depth.Choose(testLots,106,0)==null,"no phantom supply");
Check(Depth.Choose(testLots,7,0,180) is {Shop:1,Cash:960},"combine market and NPC");
var random=new Random(22);
for(int test=0;test<400;test++)
{
    int cnt=random.Next(1,10),target=random.Next(1,50),shop=random.Next(0,20);
    var lots=Enumerable.Range(0,cnt).Select(i=>new Lot(random.Next(1,20),random.Next(1,40),false,42)).ToArray();
    long? optimum=null;
    for(int mask=0;mask<1<<cnt;mask++)
    {
        int n=0;long sum=0;
        for(int i=0;i<cnt;i++)if((mask&(1<<i))!=0){n+=lots[i].Quantity;sum+=lots[i].Price(5);}
        if(n<target&&shop==0)continue;
        sum+=Math.Max(0,target-n)*shop;
        if(!optimum.HasValue||sum<optimum)optimum=sum;
    }
    if(optimum!=Depth.Choose(lots,target,5,shop)?.Cash)throw new Exception("listing optimization");
}
Check(true,"400 exhaustive listing comparisons");
var locks=new Dictionary<uint,Rule>{{10,new(Route.Gather,Reserve:4)},{11,new(Route.Vendor)},{100,new(Route.Craft)}};
var engine=new Sourcing(board,shops,recipes,new HashSet<uint>{10},true,false,locks);
var outcome=engine.Prepare(new Dictionary<Plan,int>{{finalA,1}},stock);
Check(outcome.Export(stock).Targets[10]==10&&outcome.Cash==8,"reserve, craft, gather and NPC overrides");
locks[10]=new(Route.Market,Hq:true);
Check(new Sourcing(board,shops,recipes,new HashSet<uint>{10},true,false,locks).Best(10,1).Route==Route.Unknown,"HQ-only lock refuses NQ");
var journal=new Batch{Recipe=102,Units=10,Purchases=[new("Test",10,100,0)],Seconds=[10,20,30,40]};
journal.Sales.Add(new(Market.Now,4,300,60,false));
Check(journal.Valid()&&journal.Left==6&&journal.Profit==740&&journal.Cash==1000&&journal.Payback()!=null,"partial sales, payback, cost basis");
var pathTest=Path.Combine(AppContext.BaseDirectory,"profile-test.json");
WorkshopState state=new(){Journal=[journal],Rules=locks,Current=new([new(102,3,301)],false,locks,stock,1)};
for(int i=0;i<2;i++)WorkshopState.Save(pathTest,System.Text.Json.JsonSerializer.Serialize(state,WorkshopState.Json));
File.WriteAllText(pathTest,"broken");
var restored=WorkshopState.Load(pathTest,out string warning);
Check(warning!=""&&restored.Journal.Single().Profit==740&&restored.Current?.Orders.Single().Count==3&&restored.Rules[10].Hq,"profile, ledger and backup recovery");
Check(c.Windows.Count>100,"gathering windows");
if(args.Contains("--live"))
{
    using var detail=new Market();
    var quotes=await detail.Detail(42,[24511,2],default);
    Check(quotes.Length==2&&quotes.All(x=>x.Trades.Length>0&&x.Offers.Length>0&&x.Upload>0&&x.Trades[0].Time>1000000000000),"Universalis multi-item detail");
    var one=await detail.Detail(42,[24511],default);
    Check(one.Single().Evidence(false,72).Count>0,"Universalis single item detail");
}
var artisan=Step.Artisan([new(100,5,3,0),new(101,2,2,0),new(102,3,0,0)]);
using(var json=System.Text.Json.JsonDocument.Parse(artisan))
{
    var exported=json.RootElement.GetProperty("Recipes");
    Check(exported.GetArrayLength()==2&&exported[0].GetProperty("Quantity").GetInt32()==2&&exported[1].GetProperty("ID").GetUInt32()==102,"Artisan remaining crafts in order");
}
if(args.Contains("--artisan-sample"))File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"artisan.json"),artisan);
