using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using System.Numerics;

namespace CraftMarket;

public sealed partial class Plugin
{
    static Vector4 RGB(int c, float a = 1) => new((c >> 16) / 255f, ((c >> 8) & 255) / 255f, (c & 255) / 255f, a);
    static readonly Vector4 Gold = RGB(0xF6C568), Cyan = RGB(0x5EE6EF), Amber = RGB(0xFFAE73), Mint = RGB(0x66E5B5),
        Ink = RGB(0x061425), Soft = RGB(0xADC7DC), Paper = RGB(0xEAF6FF), Rim = RGB(0x285776);
    static readonly (ImGuiCol Key, int Color)[] Palette =
    [
        (ImGuiCol.WindowBg,0x07192F),(ImGuiCol.TitleBg,0x041022),(ImGuiCol.TitleBgActive,0x041225),
        (ImGuiCol.TitleBgCollapsed,0x041225),(ImGuiCol.PopupBg,0x0C233F),(ImGuiCol.ChildBg,0x0A2039),
        (ImGuiCol.Text,0xEAF6FF),(ImGuiCol.TextDisabled,0x99BAD3),(ImGuiCol.Border,0x235272),
        (ImGuiCol.FrameBg,0x123456),(ImGuiCol.FrameBgHovered,0x19456A),(ImGuiCol.FrameBgActive,0x22587C),
        (ImGuiCol.Button,0x153C5D),(ImGuiCol.ButtonHovered,0x1B5377),(ImGuiCol.ButtonActive,0x1B6587),
        (ImGuiCol.Header,0x134864),(ImGuiCol.HeaderHovered,0x174663),(ImGuiCol.HeaderActive,0x1A5873),
        (ImGuiCol.Separator,0x1C405B),(ImGuiCol.SeparatorHovered,0x46DDE0),(ImGuiCol.SeparatorActive,0x91FBF2),
        (ImGuiCol.ScrollbarBg,0x06162B),(ImGuiCol.ScrollbarGrab,0x286187),(ImGuiCol.ScrollbarGrabHovered,0x3397B3),
        (ImGuiCol.ScrollbarGrabActive,0x56DEEA),(ImGuiCol.CheckMark,0xF6C568),(ImGuiCol.TextSelectedBg,0x246888),
        (ImGuiCol.TableHeaderBg,0x103452),(ImGuiCol.TableRowBg,0x091D35),(ImGuiCol.TableRowBgAlt,0x0D2641),
        (ImGuiCol.TableBorderLight,0x183752),(ImGuiCol.TableBorderStrong,0x255271),
        (ImGuiCol.ResizeGrip,0x235272),(ImGuiCol.ResizeGripHovered,0x38BDD2),(ImGuiCol.ResizeGripActive,0xF6C568)
    ];

    static float U => ImGui.GetFontSize();
    static float Width => ImGui.GetContentRegionAvail().X;
    static uint Color(Vector4 c) => ImGui.GetColorU32(c);
    static void Theme()
    {
        foreach (var (key, color) in Palette) ImGui.PushStyleColor(key, RGB(color));
        var u = U;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, u * .7f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(u, .8f * u));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, u * .45f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, u * .55f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, u * .42f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(.62f * u, .36f * u));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(.6f * u, .46f * u));
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(.53f * u, .36f * u));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, .65f * u);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, u);
    }
    static void EndTheme()
    {
        ImGui.PopStyleVar(11);
        ImGui.PopStyleColor(Palette.Length);
    }

    static void Glyph(FontAwesomeIcon icon, Vector4 color)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        ImGui.TextColored(color, icon.ToIconString());
        ImGui.PopFont();
    }

    static void Section(FontAwesomeIcon icon, string label, string hint = "")
    {
        Glyph(icon, Gold);
        ImGui.SameLine();
        ImGui.TextColored(Paper, label);
        if (hint.Length > 0) { ImGui.SameLine(); ImGui.TextDisabled(hint); }
    }

    static void Rule(float fraction = 1)
    {
        var a = ImGui.GetCursorScreenPos();
        var w = Width;
        var draw = ImGui.GetWindowDrawList();
        var thick = MathF.Max(2, U * .12f);
        draw.AddRectFilled(a, a + new Vector2(w, thick), Color(Rim));
        var end = a + new Vector2(w * fraction, thick);
        var left = Color(Cyan);
        var right = Color(fraction < 1 ? Cyan : Rim);
        draw.AddRectFilledMultiColor(a, end, left, right, right, left);
        ImGui.Dummy(new Vector2(0, thick));
    }

    static bool Primary(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, Gold);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, RGB(0xFFD797));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, RGB(0xE4AA4E));
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        bool clicked = ImGui.Button(text);
        ImGui.PopStyleColor(4);
        return clicked;
    }

    static bool Toggle(string label, ref bool value)
    {
        float h = U * 1.12f, w = h * 1.85f, gap = U * .46f;
        var pos = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        var hit = ImGui.InvisibleButton("##" + label, new Vector2(w + gap + ImGui.CalcTextSize(label).X, height));
        if (hit) value = !value;
        bool hover = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        var a = pos + new Vector2(0, (height - h) / 2);
        var b = a + new Vector2(w, h);
        draw.AddRectFilled(a, b, Color(value ? (hover ? RGB(0x9AF7FF) : Cyan) : (hover ? RGB(0x26618B) : RGB(0x133655))), h / 2);
        if (!value) draw.AddRect(a, b, Color(Rim), h / 2);
        draw.AddCircleFilled(a + new Vector2(value ? w - h / 2 : h / 2, h / 2), h * .36f, Color(value ? Ink : Soft));
        draw.AddText(pos + new Vector2(w + gap, (height - U) / 2), Color(value || hover ? Paper : Soft), label);
        return hit;
    }

    static readonly FontAwesomeIcon[] TabIcons = [FontAwesomeIcon.ChartLine, FontAwesomeIcon.BookOpen, FontAwesomeIcon.Hammer, FontAwesomeIcon.ShoppingBasket,FontAwesomeIcon.Coins];
    void Navigation()
    {
        var start = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        float h = 2.3f * U, w = Width, pad = .18f * U;
        draw.AddRectFilled(start, start + new Vector2(w, h), Color(RGB(0x0D2947)), h / 2);
        for (int i = 0; i < Tabs.Length; i++)
        {
            if (i != 0) ImGui.SameLine(0, 0);
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(w / Tabs.Length, h);
            var label = i == 3 ? $"{Tabs[i]}  ({basket.Count})" : Tabs[i];
            if (ImGui.InvisibleButton("##" + Tabs[i], size)) Switch(i);
            bool active = tab == i, hover = ImGui.IsItemHovered();
            var a = pos + new Vector2(pad);
            var b = pos + size - new Vector2(pad);
            if (active || hover) draw.AddRectFilled(a, b, Color(active ? RGB(0x11516B) : RGB(0x173F5F)), h / 2);
            if (active) draw.AddRect(a, b, Color(RGB(0x3AD4DF)), h / 2);
            var p = pos + (size - new Vector2(ImGui.CalcTextSize(label).X + 1.65f * U, U)) / 2;
            draw.AddText(p + new Vector2(1.65f * U, 0), Color(active || hover ? Paper : Soft), label);
            ImGui.PushFont(UiBuilder.IconFont);
            draw.AddText(p, Color(active ? Cyan : Soft), TabIcons[i].ToIconString());
            ImGui.PopFont();
        }
    }

    float progress;
    void Header()
    {
        ImGui.AlignTextToFramePadding();
        Glyph(FontAwesomeIcon.Coins, Gold);
        ImGui.SameLine();
        ImGui.TextColored(Paper, "Market board");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(9 * U);
        ImGui.BeginDisabled(scan != null);
        if (ImGui.BeginCombo("##world", catalog.Worlds.GetValueOrDefault(world) ?? "Select world"))
        {
            foreach (var w in catalog.Worlds.OrderBy(x => x.Value))
                if (ImGui.Selectable(w.Value, w.Key == world)) SetWorld(w.Key);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (Primary("Scan all items")) Start(catalog.All, false);
        ImGui.SameLine();
        if (ImGui.Button("Scan filtered items")) Start(Matching(), false);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Uses item name, job, level and HQ filters. Price and sales filters apply after the scan.");
        ImGui.EndDisabled();
        if (scan != null) { ImGui.SameLine(); if (ImGui.Button("Stop")) scan?.Cancel(); }
        ImGui.SameLine();
        var groupWidth = 7.65f * U + ImGui.CalcTextSize("HQ output").X + ImGui.CalcTextSize("Fee").X + ImGui.CalcTextSize("%").X;
        if (Width < groupWidth) ImGui.NewLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, Width - groupWidth));
        if (Toggle("HQ output", ref hq)) { Changed(); page = 0; }
        ImGui.SameLine(); ImGui.AlignTextToFramePadding(); ImGui.TextColored(Soft, "Fee");
        ImGui.SameLine(); ImGui.SetNextItemWidth(3.2f * U);
        if (ImGui.InputInt("##fee", ref fee, 0, 0)) { fee = Math.Clamp(fee, 0, 100); Changed(); }
        ImGui.SameLine(); ImGui.TextUnformatted("%");
        ImGui.PushStyleColor(ImGuiCol.Text, Soft);
        ImGui.TextWrapped(status);
        ImGui.PopStyleColor();
        Rule(scan == null ? 1 : progress);
        Navigation();
    }

    static void Amount(string value, Vector4 color)
    {
        var gap = Width - ImGui.CalcTextSize(value).X;
        if (gap > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + gap);
        ImGui.TextColored(color, value);
        if (gap < 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(value);
    }

    static void Empty(FontAwesomeIcon icon, string title, string hint)
    {
        ImGui.Spacing();
        if (ImGui.BeginChild("empty", new Vector2(0, 6 * U), true))
        {
            Section(icon, title);
            ImGui.TextWrapped(hint);
        }
        ImGui.EndChild();
    }
}
