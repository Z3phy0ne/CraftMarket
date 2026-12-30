using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Ipc;
using System.Numerics;

namespace CraftMarket;

public sealed partial class Plugin
{
    readonly ICallGateSubscriber<uint, bool> gatherCheck;
    readonly ICallGateSubscriber<string, Dictionary<uint, int>, bool, int> gatherWrite;
    sealed record ExportReport(Plan? Recipe, int Count, string Name, string Message, bool Success, GatherPlan? Materials);
    ExportReport? gatherReport;

    void GatherButton(Plan? recipe)
    {
        bool ready = gatherCheck.HasFunction && gatherWrite.HasFunction;
        ImGui.BeginDisabled(!ready);
        bool clicked = ImGui.Button("Send to Auto-Gather");
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(30 * U);
            ImGui.TextUnformatted(ready
                ? "Create or replace this Craft & Market list in GatherBuddy Reborn. Includes missing mining and botany materials for subrecipes. Does not start gathering."
                : "Enable or update GatherBuddy Reborn to use Auto-Gather lists.");
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        if (!clicked || !ready) return;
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
            var materials = GatherPlan.Build(crafts, owned, catalog.Recipes,
                id => catalog.GatheringItems.Contains(id) && gatherCheck.InvokeFunc(id));
            if (materials.Targets.Count == 0)
            {
                Report("No missing MIN or BTN items. Existing lists unchanged.", false, materials);
                return;
            }
            var accepted = materials.Send(name, (n, items, replace) => gatherWrite.InvokeFunc(n, items, replace));
            if (accepted == 0)
                Report("GatherBuddy rejected the list. Check for a name conflict.", false, materials);
            else if (accepted != materials.Targets.Count)
                Report($"GatherBuddy returned {accepted} entries for {materials.Targets.Count} targets. Check the list.", false, materials);
            else
                Report($"Auto-Gather list saved · {accepted} targets · {materials.Other.Count} to obtain separately", true, materials);
        }
        catch (OverflowException)
        {
            Report("The requested quantities are too large. Reduce the number of crafts.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Could not export materials to GatherBuddy Reborn");
            Report("Could not confirm the export. Check GatherBuddy Reborn and try again.");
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
            ImGui.TextColored(Amber, "Not sent · obtain separately");
            foreach (var (id, missing) in materials.Other.OrderBy(x => catalog.Name(x.Key)))
                ImGui.TextUnformatted($"{missing:N0}× {catalog.Name(id)}");
        }
        ImGui.EndPopup();
    }
}
