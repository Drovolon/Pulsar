using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Pulsar.Windows;

internal abstract class ControlBar : Window
{
    private const float MinWidth = 320f;
    internal const float MinOpacity = 0.2f;

    private const ImGuiWindowFlags BaseFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar |
                                               ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse |
                                               ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoResize;

    protected readonly Plugin Plugin;
    private readonly MainTab tab;
    private float resizeStartWidth;
    private bool hovered; // as of last frame

    protected ControlBar(string name, Plugin plugin, MainTab tab) : base(name, BaseFlags)
    {
        Plugin = plugin;
        this.tab = tab;
        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        Size = new Vector2(520f, 40f);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    private bool Locked => Plugin.Configuration.LockControlBars;

    public sealed override bool DrawConditions()
        => !(Plugin.Configuration.HideControlBarsInGpose && Plugin.ClientState.IsGPosing) && ShouldShow();

    protected abstract bool ShouldShow();

    public override void PreDraw()
    {
        Flags = Locked ? BaseFlags | ImGuiWindowFlags.NoMove : BaseFlags;

        // Height is always one row of widgets.
        var height = ImGui.GetFrameHeight() + (ImGui.GetStyle().WindowPadding.Y * 2f);
        ImGui.SetNextWindowSizeConstraints(new Vector2(MinWidth * ImGuiHelpers.GlobalScale, height),
                                           new Vector2(float.MaxValue, height));

        var opaque = hovered && Plugin.Configuration.ControlBarOpaqueOnHover;
        var opacity = opaque ? 1f : Math.Clamp(Plugin.Configuration.ControlBarOpacity, MinOpacity, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * opacity);
    }

    public override void PostDraw() => ImGui.PopStyleVar();

    /// <summary>Wrap popups in this, so they remain opaque.</summary>
    protected static IDisposable Opaque() => ImRaii.PushStyle(ImGuiStyleVar.Alpha, 1f);

    public sealed override void Draw()
    {
        if (!Locked)
        {
            DrawGrip();
            ImGui.SameLine();
        }

        if (UiUtil.LogoButton("open", $"Open or close Pulsar\nRight-click to {(Locked ? "unlock" : "lock")} this bar"))
            Plugin.ToggleMainUi(tab);
        ToggleLockOnRightClick();
        ImGui.SameLine();

        DrawBar();

        if (!Locked) DrawResizeHandle();

        hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows |
                                        ImGuiHoveredFlags.AllowWhenBlockedByActiveItem |
                                        ImGuiHoveredFlags.AllowWhenBlockedByPopup);
    }

    /// <summary>Draws the rest of the row, after the grip and logo button.</summary>
    protected abstract void DrawBar();

    // Three vertical lines; drag to move the bar.
    private void DrawGrip()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var size = new Vector2(10f * scale, ImGui.GetFrameHeight());
        var min = ImGui.GetCursorScreenPos();

        ImGui.InvisibleButton("##grip", size);
        var hot = ImGui.IsItemHovered() || ImGui.IsItemActive();
        if (ImGui.IsItemActive())
            ImGui.SetWindowPos(ImGui.GetWindowPos() + ImGui.GetIO().MouseDelta);
        if (hot) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        if (ImGui.IsItemHovered() && !ImGui.IsItemActive())
            ImGui.SetTooltip("Drag to move\nRight-click to lock");
        ToggleLockOnRightClick();

        var col = ImGui.GetColorU32(hot ? ImGuiCol.Text : ImGuiCol.TextDisabled);
        var dl = ImGui.GetWindowDrawList();
        var inset = size.Y * 0.2f;
        for (var i = 0; i < 3; i++)
        {
            var x = min.X + ((1.5f + (i * 3.5f)) * scale);
            dl.AddLine(new Vector2(x, min.Y + inset), new Vector2(x, min.Y + size.Y - inset), col, 1f * scale);
        }
    }

    private void DrawResizeHandle()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var winMin = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        var width = MathF.Max(ImGui.GetStyle().WindowPadding.X, 6f * scale);
        var min = new Vector2(winMin.X + winSize.X - width, winMin.Y);

        // The window's own clip rect cuts off part of the padding.
        ImGui.PushClipRect(winMin, winMin + winSize, false);
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton("##resize", new Vector2(width, winSize.Y));
        if (ImGui.IsItemActivated()) resizeStartWidth = winSize.X;
        var active = ImGui.IsItemActive();
        var hot = active || ImGui.IsItemHovered();
        if (active)
        {
            var target = resizeStartWidth + ImGui.GetMouseDragDelta(ImGuiMouseButton.Left, 0f).X;
            ImGui.SetWindowSize(new Vector2(MathF.Max(MinWidth * scale, target), winSize.Y));
        }

        if (hot)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
            var x = winMin.X + winSize.X - (width * 0.5f);
            var inset = winSize.Y * 0.25f;
            ImGui.GetWindowDrawList().AddLine(new Vector2(x, winMin.Y + inset), new Vector2(x, winMin.Y + winSize.Y - inset),
                                              ImGui.GetColorU32(ImGuiCol.Text), 2f * scale);
        }

        ImGui.PopClipRect();
    }

    // Right-clicking the previous item locks or unlocks the bars.
    private void ToggleLockOnRightClick()
    {
        if (!ImGui.IsItemClicked(ImGuiMouseButton.Right)) return;
        Plugin.Configuration.LockControlBars = !Locked;
        Plugin.Configuration.Save();
    }
}
