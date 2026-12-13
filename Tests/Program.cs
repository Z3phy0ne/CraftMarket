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
