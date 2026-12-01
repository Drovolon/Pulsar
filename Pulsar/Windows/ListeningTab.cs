using System;
using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Pulsar.Listening;

namespace Pulsar.Windows;

internal sealed class ListeningTab(Plugin plugin, UiTheme theme)
{
    // Dropdown order; BarModeLabels lines up with it.
    private static readonly ListeningBarMode[] BarModes =
    [
        ListeningBarMode.WhileAnyonePlaying, ListeningBarMode.WhileListening, ListeningBarMode.Always,
        ListeningBarMode.Never,
    ];

    private static readonly string[] BarModeLabels = ["While anyone is playing", "While listening", "Always", "Never"];

    // Reused across frames to avoid allocations
    private readonly List<CardOption> options = [];
    private readonly List<Action> actions = [];

    public void Draw()
    {
        var listening = plugin.Listening;
        if (listening is null) // this shouldn't happen unless something went horribly wrong during loading
            return;

        var sources = listening.View ?? []; // lock-free snapshot
        var active = ListeningUi.ActiveSource(sources);

        // An unknown saved value behaves as the default, so show it as that.
        var barMode = plugin.Configuration.ListeningBarVisibility;
        var barIndex = Math.Max(0, Array.IndexOf(BarModes, barMode));
        if (UiUtil.LabeledCombo("Show control bar:", "##showbar", BarModeLabels, barIndex) is { } picked)
        {
            plugin.Configuration.ListeningBarVisibility = BarModes[picked];
            plugin.Configuration.Save();
        }

        UiUtil.SectionHeader(theme, "VOLUME");
        ListeningUi.DrawMixer(plugin, theme, listening, active);

        UiUtil.SectionHeader(theme, "SOURCE");
        DrawSourceCards(listening, sources);
    }

    private void DrawSourceCards(ListeningManager listening, IReadOnlyList<PairView> sources)
    {
        options.Clear();
        actions.Clear();

        options.Add(new CardOption("Off", "Silence. Ignore nearby broadcasters.", theme.Silent));
        actions.Add(() => ListeningUi.SetAmbient(plugin, false));

        options.Add(new CardOption("Autoplay nearby", "Play whoever's nearby, one at a time.", theme.Accent));
        actions.Add(() => ListeningUi.SetAmbient(plugin, true));

        var selected = listening.HasPin ? -1 : listening.AutoPlay ? 1 : 0;

        foreach (var p in sources)
        {
            options.Add(new CardOption(p.NameOrFallback, ListeningUi.DescribeTrack(p), theme.Accent,
                                       ListeningUi.StatusText(p, listening),
                                       p.Pinned ? null : ListeningUi.PinTooltip(p),
                                       p is { Active: true, Pinned: false } ? "(autoplaying)" : null));
            var ident = p.Ident;
            actions.Add(() => listening.SetActive(ident));
            if (p.Pinned) selected = options.Count - 1;
        }

        if (sources.Count == 0)
        {
            ImGui.TextDisabled("No one nearby is broadcasting.");
            ImGuiHelpers.ScaledDummy(15f);
        }

        var width = ImGui.GetContentRegionAvail().X;
        var clicked = CardGroup.Draw("##sources", System.Runtime.InteropServices.CollectionsMarshal.AsSpan(options),
                                     selected, width);
        if (clicked >= 0)
            actions[clicked]();
    }
}
