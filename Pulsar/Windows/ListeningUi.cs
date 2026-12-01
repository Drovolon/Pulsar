using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Pulsar.Listening;

namespace Pulsar.Windows;

/// <summary>Listening widgets and actions shared by the Listening tab and the listening control bar.</summary>
internal static class ListeningUi
{
    // Edits not yet reflected in ListeningManager's published view. Framework thread only.
    private static readonly Pending<float> MasterVolumeEdit = new();
    private static readonly Pending<bool> MasterMutedEdit = new();
    private static readonly Pending<float> PairVolumeEdit = new();
    private static readonly Pending<bool> PairMutedEdit = new();
    private static ulong PairEditIdent;

    internal static bool MasterMuted(ListeningManager listening) => MasterMutedEdit.Resolve(listening.MasterMuted);

    internal static void ToggleMasterMuted(ListeningManager listening)
    {
        var muted = !MasterMuted(listening);
        MasterMutedEdit.Set(muted);
        listening.SetMasterMuted(muted);
    }

    internal static PairView? ActiveSource(IReadOnlyList<PairView> sources)
    {
        foreach (var p in sources)
            if (p.Active)
                return p;
        return null;
    }

    // Master fader, plus a fader for the active source.
    internal static void DrawMixer(Plugin plugin, UiTheme theme, ListeningManager listening, PairView? active)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var activeName = active is { } a0 ? a0.NameOrFallback : "Not playing";

        var muteWidth = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X;
        var avail = ImGui.GetContentRegionAvail().X;
        var maxCol = avail - (64f * scale) - muteWidth;
        var col = MathF.Max(ImGui.CalcTextSize("Master").X, ImGui.CalcTextSize(activeName).X) + (12f * scale);
        col = MathF.Min(col, MathF.Max(60f * scale, maxCol));

        var masterVolume = MasterVolumeEdit.Resolve(listening.MasterVolume);
        var master = UiUtil.Fader(theme, "master", "Master", ref masterVolume, MasterMuted(listening), labelWidth: col);
        if (master.Changed)
        {
            MasterVolumeEdit.Set(masterVolume);
            listening.SetMasterVolume(masterVolume);
        }

        if (master.Committed)
        {
            plugin.Configuration.ListeningMasterVolume = masterVolume;
            plugin.Configuration.Save();
        }

        if (master.MuteToggled)
            ToggleMasterMuted(listening);

        if (active is { } a)
        {
            if (a.Ident != PairEditIdent)
            {
                PairVolumeEdit.Clear();
                PairMutedEdit.Clear();
                PairEditIdent = a.Ident;
            }

            var vol = PairVolumeEdit.Resolve(a.Volume);
            var muted = PairMutedEdit.Resolve(a.Muted);
            var r = UiUtil.Fader(theme, "active", activeName, ref vol, muted, labelWidth: col,
                                 sliderTooltip:
                                 $"Volume control just for {a.NameOrFallback}. Stacks with master (ex: 50% master + 50% here == 25% volume).");
            if (r.Changed)
            {
                PairVolumeEdit.Set(vol);
                listening.SetPairVolume(a.Ident, vol);
            }

            if (r.Committed && a.DisplayName is { } persistName)
            {
                plugin.Configuration.ListeningPairVolumes[persistName] = vol;
                plugin.Configuration.Save();
            }

            if (r.MuteToggled)
            {
                PairMutedEdit.Set(!muted);
                listening.SetPairMuted(a.Ident, !muted);
            }
        }
        else
        {
            var zero = 0f;
            UiUtil.Fader(theme, "active", "Not playing", ref zero, false, false, col);
        }
    }

    // Drops any pin and picks between "Off" and "Autoplay nearby".
    internal static void SetAmbient(Plugin plugin, bool auto)
    {
        plugin.Listening?.Unpin();
        plugin.Listening?.SetAutoPlay(auto);
        plugin.Configuration.ListeningAutoPlay = auto;
        plugin.Configuration.Save();
    }

    internal static string PinTooltip(in PairView p) =>
        $"Override Autoplay: play {p.NameOrFallback} or no one (until you re-log).";

    internal static string StatusText(in PairView p, ListeningManager listening)
    {
        if (!p.Active)
            return "(in range)";
        var playback = listening.Playback;
        if (playback.Position is { } pos &&
            pos.Total > TimeSpan.Zero &&
            playback.Status is ListenerPlaybackStatus.Playing or ListenerPlaybackStatus.Paused)
        {
            return $"{UiUtil.FormatTime(pos.Current)} / {UiUtil.FormatTime(pos.Total)}" +
                   (playback.Status == ListenerPlaybackStatus.Paused ? " (paused)" : "");
        }

        return playback.Status switch
        {
            ListenerPlaybackStatus.Loading => "(loading...)",
            ListenerPlaybackStatus.Paused => "(paused)",
            ListenerPlaybackStatus.Ended => "(ended)",
            ListenerPlaybackStatus.Failed => "(failed)",
            _ => "(not playing)",
        };
    }

    /// <summary>
    /// Human-readable description of what's playing.
    /// </summary>
    internal static string DescribeTrack(in PairView p)
    {
        if (p.Meta?.DisplayName is { Length: > 0 } displayName)
            return displayName;
        if (p.Meta?.OriginalFileName is { Length: > 0 } name)
            return name;
        return p.FilePath is { } fp ? Path.GetFileName(fp) : "(no track)";
    }
}
