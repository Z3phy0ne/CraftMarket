using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace CraftMarket;

public sealed partial class Plugin
{
    sealed record ExportReport(Plan? Recipe, int Count, string Name, string Message, bool Success, GatherPlan? Materials);
    ExportReport? gatherReport;

    void GatherButton(Plan? recipe)
    {
        bool clicked = ImGui.Button("Copy Auto-Gather list");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(30 * U);
            ImGui.TextUnformatted("Copy mining and botany targets, including subrecipes. In GatherBuddy Reborn, open Auto-Gather and choose Import from clipboard.");
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        if (!clicked) return;
        var count = recipe == null ? 0 : batches;
        var name = recipe == null ? "C&M - Shopping list" : $"C&M - {catalog.Name(recipe.Id)} ({recipe.Profession} #{recipe.RecipeId})";
        name = name.Replace('/', '-').Replace('\\', '-');
        void Report(string message, bool success = false, GatherPlan? materials = null)
            => gatherReport = new(recipe, count, name, message, success, materials);
        try
        {
            if (!player.IsLoaded || player.ContentId != character)
            {
                Report("Wait for your character to load, then try again.");
                return;
            }
            nextSnapshot = 0;
            Snapshot();
            var crafts = recipe == null ? basket : new Dictionary<Plan, int> { { recipe, count } };
            var materials = GatherPlan.Build(crafts, owned, catalog.Recipes, catalog.GatheringItems.Contains);
            var text = materials.ToClipboardText(name);
            if (text == null)
            {
                Report("No missing MIN or BTN items. Clipboard unchanged.", false, materials);
                return;
            }
            ImGui.SetClipboardText(text);
            if (ImGui.GetClipboardText() != text)
            {
                Report("Could not verify the clipboard. Try copying again.");
                return;
            }
            Report($"Copied {materials.Targets.Count} targets · {materials.Other.Count} to obtain separately · Auto-Gather > Import from clipboard", true, materials);
        }
        catch (OverflowException)
        {
            Report("The requested quantities are too large. Reduce the number of crafts.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Could not export materials to GatherBuddy Reborn");
            Report("Could not copy the Auto-Gather list. Try again.");
        }
    }

    void GatherFeedback(Plan? recipe)
    {
        if (gatherReport is not { } report || report.Recipe != recipe || report.Count != (recipe == null ? 0 : batches)) return;
        ImGui.TextColored(report.Success ? Mint : Amber, report.Message);
        if (report.Materials is not { } materials) return;
        ImGui.SameLine();
        if (ImGui.SmallButton("View export")) ImGui.OpenPopup("gatherReport");
        ImGui.SetNextWindowSizeConstraints(new Vector2(26 * U, 0), new Vector2(46 * U, 23 * U));
        if (!ImGui.BeginPopup("gatherReport")) return;
        ImGui.TextColored(Gold, report.Name);
        if (materials.Targets.Count > 0)
        {
            ImGui.TextColored(Cyan, "Requested inventory targets");
            foreach (var (id, total) in materials.Targets.OrderBy(x => catalog.Name(x.Key)))
                ImGui.TextUnformatted($"{total:N0}× {catalog.Name(id)}");
        }
        if (materials.Other.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextColored(Amber, "Not copied · obtain separately");
            foreach (var (id, missing) in materials.Other.OrderBy(x => catalog.Name(x.Key)))
                ImGui.TextUnformatted($"{missing:N0}× {catalog.Name(id)}");
        }
        ImGui.EndPopup();
    }
}
