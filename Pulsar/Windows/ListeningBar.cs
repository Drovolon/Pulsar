using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Pulsar.Listening;

namespace Pulsar.Windows;

/// <summary>
/// Floating bar for whoever you're listening to. When it shows is up to
/// <see cref="Configuration.ListeningBarVisibility"/>.
/// </summary>
internal sealed class ListeningBar(Plugin plugin, UiTheme theme)
    : ControlBar("Pulsar Listening###pulsar-listening-bar", plugin, MainTab.Listening)
{
    private static readonly ListeningBarMode[] BarModes =
    [
        ListeningBarMode.WhileAnyonePlaying, ListeningBarMode.WhileListening, ListeningBarMode.Always,
        ListeningBarMode.Never,
    ];

    private static readonly string[] BarModeLabels = ["While anyone is playing", "While listening", "Always", "Never"];

    internal static void DrawVisibilityCombo(Configuration config, string label, float labelWidth = 0f)
    {
        var index = Math.Max(0, Array.IndexOf(BarModes, config.ListeningBarVisibility));
        if (UiUtil.LabeledCombo(label, "##listening-bar-mode", BarModeLabels, index, labelWidth) is not { } picked) return;
        config.ListeningBarVisibility = BarModes[picked];
        config.Save();
    }

    protected override bool ShouldShow()
    {
        if (Plugin.Listening is not { } listening) return false;
        return Plugin.Configuration.ListeningBarVisibility switch
        {
            ListeningBarMode.Never => false,
            ListeningBarMode.Always => true,
            ListeningBarMode.WhileListening => ListeningUi.ActiveSource(listening.View) is not null,
            _ => listening.View.Count > 0,
        };
    }

    protected override void DrawBar()
    {
        if (Plugin.Listening is not { } listening) return;
        var sources = listening.View;
        var active = ListeningUi.ActiveSource(sources);

        var scale = ImGuiHelpers.GlobalScale;

        using (theme.IconTextFont.Push())
        {
            var name = UiUtil.Ellipsize(active?.NameOrFallback ?? "Not listening", 150f * scale);
            if (ImGui.Button($"{name} {FontAwesomeIcon.CaretDown.ToIconString()}###source"))
                ImGui.OpenPopup("sources");
        }

        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Choose who to listen to");
        DrawSourcePopup(listening, sources);

        ImGui.SameLine();
        var masterMuted = ListeningUi.MasterMuted(listening);
        var silent = masterMuted || active is { Muted: true };
        if (UiUtil.IconButton("volume", silent ? FontAwesomeIcon.VolumeMute : FontAwesomeIcon.VolumeUp,
                              $"Volume\nRight-click to {(masterMuted ? "unmute" : "mute")} master"))
            ImGui.OpenPopup("volume");
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            ListeningUi.ToggleMasterMuted(listening);
        using (Opaque())
        {
            ImGui.SetNextWindowSize(new Vector2(340f * scale, 0f));
            if (ImGui.BeginPopup("volume"))
            {
                ListeningUi.DrawMixer(Plugin, theme, listening, active);
                ImGui.EndPopup();
            }
        }

        ImGui.SameLine();
        if (active is not { } source)
        {
            // Nothing is selected to play.
            var none = 0f;
            var nearby = sources.Count switch
            {
                0 => "No one nearby is broadcasting",
                1 => $"{sources[0].NameOrFallback} is broadcasting nearby",
                _ => $"{sources.Count} broadcasters nearby",
            };
            UiUtil.TrackBox(theme, "##track", ImGui.GetContentRegionAvail().X, nearby, null, ref none, 0f, false, false);
            return;
        }

        var playback = listening.Playback;
        var value = 0f;
        var max = 0f;
        if (playback.Position is { } pos)
        {
            value = (float)pos.Current.TotalSeconds;
            max = (float)pos.Total.TotalSeconds;
        }

        UiUtil.TrackBox(theme, "##track", ImGui.GetContentRegionAvail().X, ListeningUi.DescribeTrack(source),
                        ListeningUi.StatusText(source, listening), ref value, max,
                        playback.Status == ListenerPlaybackStatus.Playing, false);
    }

    private void DrawSourcePopup(ListeningManager listening, IReadOnlyList<PairView> sources)
    {
        using var opaque = Opaque();
        if (!ImGui.BeginPopup("sources")) return;

        var ambient = !listening.HasPin;
        if (ImGui.Selectable("Off", ambient && !listening.AutoPlay))
            ListeningUi.SetAmbient(Plugin, false);
        if (ImGui.Selectable("Autoplay nearby", ambient && listening.AutoPlay))
            ListeningUi.SetAmbient(Plugin, true);

        ImGui.Separator();
        foreach (var p in sources)
        {
            if (ImGui.Selectable($"{p.NameOrFallback}###{p.Ident:X}", p.Pinned))
                listening.SetActive(p.Ident);
            if (!p.Pinned && ImGui.IsItemHovered()) ImGui.SetTooltip(ListeningUi.PinTooltip(p));
            ImGui.SameLine();
            ImGui.TextDisabled(ListeningUi.DescribeTrack(p) + (p is { Active: true, Pinned: false } ? " (autoplaying)" : ""));
        }

        ImGui.EndPopup();
    }
}
