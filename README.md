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

## Find a craft

Open **`/craftmarket`** or **`/gils`**. The plugin starts on your home world. Select a different world to price both purchases and sales there.

- **Catalog** includes recipes even when prices are missing. Search for an item, select a recipe, and click **Refresh prices** for a quick check.
- **Scan filtered items** uses your item name, job, level, and HQ filters. **Scan all items** can take several minutes. You can stop a scan and keep completed batches.
- **Opportunities** shows recipes that meet your profit, budget, freshness, and demand filters. Lower difficulty scores mean easier recipes. The score uses recipe level, stars, ingredient count, books, specialization, and Expert status. The level filter does not check gear or unlocked books.
- **Recipe** shows per-unit sales, per-craft costs, and expandable ingredients. Look for gathering areas, vendors, subrecipes, and links to Garland Tools. Some sources and unlock conditions may be missing.
- **Shopping list** combines direct ingredients and subtracts items in your four inventory bags and crystal inventory. Retainers and saddlebags are excluded. The list lasts for the current session.

## Reading estimates

Profit is estimated revenue for one craft after a configurable selling fee (5% by default), minus the market value of all direct ingredients, including crystals and materials you own. The unit price uses average sales capped at the lowest listing when available. Missing sales history or ingredient prices leave profit unknown.

NQ and HQ sales are separate. Ingredients use the cheaper available quality. HQ estimates assume a successful HQ craft. Prices may be stale and do not account for stack sizes, available quantities, purchase fees, or travel. Check the Market Board before buying.

Scans send world and item IDs to Universalis. Inventory and character details stay local. Bulk scans reuse prices fetched in the past 15 minutes. The plugin does not buy, sell, or craft items.

## Development

Requires .NET 10 SDK and Dalamud API 15 libraries. Run these commands from the project root, replacing the example path with your local game data directory.

```powershell
dotnet build CraftMarket.csproj -c Release
dotnet run --project Tests -- "C:\path\to\game\sqpack"
```

Add `--live` after the path to exercise the Universalis integration. The packaged plugin is written to `bin/Release/CraftMarket/latest.zip`.

