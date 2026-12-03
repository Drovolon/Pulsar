using System;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using NAudio.Wave;
using Pulsar.Broadcast;
using Pulsar.Broadcast.Beefweb;
using Pulsar.Broadcast.Local;

namespace Pulsar.Windows;

internal sealed class BroadcastBar(Plugin plugin, UiTheme theme)
    : ControlBar("Pulsar Broadcast###pulsar-broadcast-bar", plugin, MainTab.Broadcast)
{
    private static readonly Vector4 LiveColor = new(0.78f, 0.22f, 0.22f, 1f);
    private static readonly Vector4 PendingColor = new(0.75f, 0.55f, 0.15f, 1f);

    private readonly SeekDrag seek = new();

    private bool Beefweb => Plugin.Configuration.BroadcastMode == BroadcastMode.Beefweb;

    private static readonly string[] BarModeLabels = ["While broadcasting", "Always", "Never"];

    internal static void DrawVisibilityCombo(Configuration config, string label, float labelWidth = 0f)
    {
        var mode = config.BroadcastBarVisibility;
        if (!Enum.IsDefined(mode)) mode = BroadcastBarMode.WhileBroadcasting;
        if (UiUtil.LabeledCombo(label, "##broadcast-bar-mode", BarModeLabels, (int)mode, labelWidth) is not { } picked) return;
        config.BroadcastBarVisibility = (BroadcastBarMode)picked;
        config.Save();
    }

    protected override bool ShouldShow()
    {
        var mode = Plugin.Configuration.BroadcastBarVisibility;
        if (mode == BroadcastBarMode.Never || Plugin.Broadcast is not { } broadcast) return false;
        if (mode == BroadcastBarMode.Always || broadcast.OnAir) return true;
        return Beefweb
                   ? broadcast.ActiveBeefweb is { Status.Connected: true, Current: not null }
                   : broadcast.ActiveLocalSource?.State is PlaybackState.Playing or PlaybackState.Paused;
    }

    protected override void DrawBar()
    {
        if (Plugin.Broadcast is not { } broadcast) return;

        if (Beefweb)
        {
            var watcher = broadcast.ActiveBeefweb;
            if (watcher is not null)
            {
                BroadcastTab.DrawTransport(watcher);
                ImGui.SameLine();
            }

            DrawOnAir(broadcast);
            ImGui.SameLine();
            DrawBeefwebTrack(watcher);
        }
        else
        {
            var player = broadcast.ActiveLocalSource;
            if (player is not null)
            {
                BroadcastTab.DrawTransport(player);
                ImGui.SameLine();
                DrawMonitor(player);
                ImGui.SameLine();
            }

            DrawOnAir(broadcast);
            ImGui.SameLine();
            DrawLocalTrack(player);
        }
    }

    private void DrawMonitor(LocalSource player)
    {
        var monitor = Plugin.Monitor;
        monitor.Sync(player);

        if (UiUtil.IconButton("monitor", monitor.Muted ? FontAwesomeIcon.VolumeMute : FontAwesomeIcon.VolumeUp,
                              $"Monitor volume\nRight-click to {(monitor.Muted ? "unmute" : "mute")}"))
            ImGui.OpenPopup("monitor-volume");
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) // right click mute! yay convenience
            monitor.ToggleMute(player);

        using var opaque = Opaque();
        ImGui.SetNextWindowSize(new Vector2(260f * ImGuiHelpers.GlobalScale, 0f));
        if (!ImGui.BeginPopup("monitor-volume")) return;
        BroadcastTab.DrawMonitorVolume(monitor, player);
        ImGui.EndPopup();
    }

    private static void DrawOnAir(BroadcastManager broadcast)
    {
        var status = broadcast.BroadcastStatus;
        var onAir = broadcast.OnAir;
        Vector4? color = status.Phase switch
        {
            BroadcastPhase.OffAir => null,
            BroadcastPhase.Live => LiveColor,
            _ => PendingColor,
        };

        bool pressed;
        if (color is { } c)
        {
            using var colors = ImRaii.PushColor(ImGuiCol.Button, c)
                                     .Push(ImGuiCol.ButtonHovered, c with { W = 0.85f })
                                     .Push(ImGuiCol.ButtonActive, c with { W = 0.7f });
            pressed = ImGui.Button("ON AIR");
        }
        else
        {
            using var dim = ImRaii.PushColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
            pressed = ImGui.Button("ON AIR");
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{BroadcastTab.StatusText(status)}\nClick to go {(onAir ? "off" : "on")} air.");
        if (pressed) broadcast.SetOnAir(!onAir);
    }

    private void DrawLocalTrack(LocalSource? player)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var loaded = player?.State is PlaybackState.Playing or PlaybackState.Paused;
        var name = loaded && player!.CurrentTrack is { } track ? track.DisplayName : "Not playing";

        if (!loaded || player!.Position is not { } pos || pos.Total <= TimeSpan.Zero)
        {
            seek.Reset();
            var empty = 0f;
            UiUtil.TrackBox(theme, "##track", width, name, null, ref empty, 0f, false, false);
            return;
        }

        var shown = TimeSpan.FromSeconds(seek.Track((float)pos.Current.TotalSeconds));
        var r = UiUtil.TrackBox(theme, "##track", width, name,
                                $"{UiUtil.FormatTime(shown)} / {UiUtil.FormatTime(pos.Total)}", ref seek.Value,
                                (float)pos.Total.TotalSeconds, player.State == PlaybackState.Playing, true);
        if (seek.Apply(r) is { } target)
            player.Seek(TimeSpan.FromSeconds(target));
    }

    private void DrawBeefwebTrack(Watcher? watcher)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var value = 0f;
        var max = 0f;

        if (watcher?.Status.Unsyncable is { } uns)
        {
            UiUtil.TrackBox(theme, "##track", width, $"Can't sync '{uns.Track}'", null, ref value, max, false, false);
            return;
        }

        if (watcher?.Current is not { } snap)
        {
            UiUtil.TrackBox(theme, "##track", width, "Not playing", null, ref value, max, false, false);
            return;
        }

        var name = !string.IsNullOrEmpty(snap.Meta.DisplayName) ? snap.Meta.DisplayName : Path.GetFileName(snap.FilePath);
        string? trailing = null;
        var total = TimeSpan.FromMilliseconds(snap.Meta.DurationMs);
        if (total > TimeSpan.Zero)
        {
            var elapsed = snap.Position + (snap.IsPlaying ? DateTimeOffset.UtcNow - snap.AsOf : TimeSpan.Zero);
            if (elapsed > total) elapsed = total;
            value = (float)elapsed.TotalSeconds;
            max = (float)total.TotalSeconds;
            trailing = $"{UiUtil.FormatTime(elapsed)} / {UiUtil.FormatTime(total)}";
        }

        UiUtil.TrackBox(theme, "##track", width, name, trailing, ref value, max, snap.IsPlaying, false);
    }
}
