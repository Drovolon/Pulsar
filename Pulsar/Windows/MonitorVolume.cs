using Pulsar.Broadcast.Local;

namespace Pulsar.Windows;

/// <summary>
/// Volume and mute for the broadcast local monitor. Shared by the broadcast tab and control bar.
/// </summary>
internal sealed class MonitorVolume(Configuration config)
{
    private LocalSource? applied;

    public float Volume { get; private set; } = config.MonitorVolume;
    public bool Muted { get; private set; }

    /// <summary>Pushes the current volume to a newly loaded player. Call before drawing its controls.</summary>
    public void Sync(LocalSource? player)
    {
        if (player is null || ReferenceEquals(player, applied)) return;
        Apply(player);
        applied = player;
    }

    public void Set(LocalSource player, float volume)
    {
        Volume = volume;
        Apply(player);
    }

    public void ToggleMute(LocalSource player)
    {
        Muted = !Muted;
        Apply(player);
    }

    public void Save()
    {
        config.MonitorVolume = Volume;
        config.Save();
    }

    private void Apply(LocalSource player) => player.Volume(Muted ? 0f : Volume);
}
