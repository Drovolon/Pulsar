using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Pulsar.AudioHost.Playback;

/// <summary>
/// A WASAPI player that disposes the MMDevice too.
/// </summary>
internal sealed class EndpointPlayer : IWavePlayer
{
    private readonly MMDevice endpoint;
    private readonly WasapiPlayer player;

    private EndpointPlayer(MMDevice endpoint, WasapiPlayer player)
    {
        this.endpoint = endpoint;
        this.player = player;
    }

    /// <summary>The id of the endpoint this player is bound to.</summary>
    public string EndpointId { get; private init; } = "";

    /// <summary>Binds to the current default playback endpoint (Render/Console, as WasapiPlayerBuilder does).</summary>
    public static EndpointPlayer OnDefaultEndpoint()
    {
        using var enumerator = new MMDeviceEnumerator();
        var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        try
        {
            var id = endpoint.ID;
            var player = new WasapiPlayerBuilder().WithDevice(endpoint).WithMmcssThreadPriority().Build();
            return new EndpointPlayer(endpoint, player) { EndpointId = id };
        }
        catch
        {
            endpoint.Dispose();
            throw;
        }
    }

    public event EventHandler<StoppedEventArgs> PlaybackStopped
    {
        add => player.PlaybackStopped += value;
        remove => player.PlaybackStopped -= value;
    }

    public float Volume
    {
        get => player.Volume;
        set => player.Volume = value;
    }

    public PlaybackState PlaybackState => player.PlaybackState;
    public WaveFormat OutputWaveFormat => player.OutputWaveFormat;

    public void Init(IWaveProvider waveProvider) => player.Init(waveProvider);
    public void Play() => player.Play();
    public void Pause() => player.Pause();
    public void Stop() => player.Stop();

    public void Dispose()
    {
        try
        {
            player.Dispose();
        } finally
        {
            endpoint.Dispose();
        }
    }
}
