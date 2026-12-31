<img src="images/icon.png" width="80" alt="Craft & Market icon" align="right" />

# Craft & Market

A Dalamud plugin for Final Fantasy XIV that ranks craftable Market Board items by difficulty, estimated profit, or sales volume. It uses local game data for recipes and [Universalis](https://universalis.app/) for market prices.

## Install

1. Open `/xlsettings` and go to **Experimental → Custom Plugin Repositories**.
2. Add the [ShadowRealm repository](https://github.com/Z3phy0ne/ShadowRealm) URL below and save. If you already use ShadowRealm, skip this step.
3. Open `/xlplugins`, find **Craft & Market**, and install it. Disable any development copy first.

```text
https://raw.githubusercontent.com/Z3phy0ne/ShadowRealm/main/repo.json
```

## Workshop in 3.0

Open **/gils**, select your sale world and scan your filtered catalog. Open **Workshop → Readiness** and import the equipped crafting job, or fill in your stats. In **Today**, set your available gil and minutes, then select **Find my top three**. Choose **Check shortlisted stacks** before committing money. **Start this plan** replaces the active shopping list. Use **My plans** to keep a named copy first.

[Workshop guide and calculation limits](WORKSHOP.md)

## Find a craft

Open **`/craftmarket`** or **`/gils`**. The plugin starts on your home world. Select a different world to price both purchases and sales there.

- **Catalog** includes recipes even when prices are missing. Search for an item, select a recipe, and click **Refresh prices** for a quick check.
- **Scan filtered items** uses your item name, job, level, and HQ filters. **Scan all items** can take several minutes. You can stop a scan and keep completed batches.
- **Opportunities** shows recipes that meet your profit, budget, freshness, and demand filters. Lower difficulty scores mean easier recipes. The score uses recipe level, stars, ingredient count, books, specialization, and Expert status. The level filter only checks levels. Use Workshop → Readiness for additional gear and book filters.
- **Recipe** shows per-unit sales, per-craft costs, and expandable ingredients. Look for gathering areas, vendors, subrecipes, and links to Garland Tools. Some sources and unlock conditions may be missing.
- **Shopping list** combines ingredients, subtracts items in your four inventory bags and crystal inventory, and groups the remaining work by source. Retainers and saddlebags are excluded. The active list is saved locally per character.

## Compare material sources

**Prefer NPC vendors** includes mapped gil shops in the comparison. The plugin chooses the lowest known total for the required quantity among shop purchases, market purchases and crafting whole batches. Vendors win ties. Disable this option to exclude vendors. Conditional offers and shops with no known location do not set the price. Some shops or areas may still require unlocks. In Recipe, expand a material and click **Vendors**, then **Map** to flag a known location. The same buttons are available for NPC purchases in Shopping list.

**Gather materials** assigns eligible Market Board inputs to mining or botany. Gathering has no direct cash cost, but profit uses the replacement value of these inputs. The **To spend** figure only counts actual purchases after inventory. The quick catalog compares each ingredient separately. Workshop adds time, gear, stack and travel comparisons on dedicated pages. The shopping list pools shared intermediates before sourcing. Disable gathering to plan purchases instead.

**Refresh prices** also scans ingredients used by subrecipes. The batch profit estimate considers whole production batches. The shopping list reuses extra intermediate output.

## Copy materials to GatherBuddy Reborn

1. Choose a recipe and set **Crafts**, or combine several recipes in **Shopping list**.
2. Select **Copy Auto-Gather list**. **View export** shows inventory targets and materials to obtain separately. The **Copy missing items** button still copies plain text for your own notes.
3. In [GatherBuddy Reborn](https://github.com/FFXIV-CombatReborn/GatherBuddyReborn), open **Auto-Gather → Import from clipboard**, enter a list name and confirm **Import**. Enable the imported list when ready.

This uses GatherBuddy's version 6 clipboard format. Craft & Market can copy a list even when GatherBuddy is closed. Importing creates a new list. It does not update an existing one. If there are no missing gathering materials, the clipboard stays unchanged.

The exporter uses the same sourcing options and inventory as the shopping list. Only Gathering rows are copied. When no price is available, the planner can fall back to the least difficult subrecipe. If you have 5 of 12 ore, the target is 12 so GatherBuddy can collect the remaining 7. Check GatherBuddy's own retainer settings if counts differ. Fish, drops and other unsupported materials stay in the separate breakdown.

## Reading estimates

Profit is estimated revenue for one craft after a configurable selling fee (5% by default), minus the estimated cost of sourcing all ingredients, including crystals and materials you own. The unit price uses average sales capped at the lowest listing when available. Missing sales history or ingredient prices leave profit unknown.

NQ and HQ sales are separate. Ingredients use the cheaper available quality. HQ estimates assume a successful HQ craft. Quick estimates use unit prices. Detailed checks use whole listings when available and show surplus. Set the buy fee separately in Market details. Travel estimates are separate. Check the Market Board before buying.

Scans send world and item IDs to Universalis. Inventory and character details stay local. Bulk scans reuse prices fetched in the past 15 minutes. The plugin does not buy, sell, or craft items.

## Development

Requires .NET 10 SDK and Dalamud API 15 libraries. Run these commands from the project root, replacing the example path with your local game data directory.

```powershell
dotnet build CraftMarket.csproj -c Release
dotnet run --project Tests -- "C:\path\to\game\sqpack"
```

Add `--live` after the path to exercise the Universalis integration. The packaged plugin is written to `bin/Release/CraftMarket/latest.zip`.
