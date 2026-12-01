using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Pulsar.Common;
using Pulsar.Common.Api;
using Serilog;

namespace Pulsar.AudioHost.Playback;

internal sealed class ProgressProvider(IWaveProvider source, WaveStream clock, Action<PlaybackPosition> report)
    : IWaveProvider
{
    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(Span<byte> buffer)
    {
        var n = source.Read(buffer);
        report(new PlaybackPosition(clock.CurrentTime, clock.TotalTime));
        return n;
    }
}

/// <summary>
/// FilePlayer uses NAudio to actually *play* audio files. Like, audible to the user.
/// It's a pretty simple API: play a file path, stop playing, adjust volume, seek to a position.
/// 
/// Exposes one ordered stream of state updates. Natural ends and failures include
/// the stopped state and end reason in the same update.
/// </summary>
public sealed class FilePlayer
{
    private readonly Channel<PlaybackCommand> mailbox =
        Channel.CreateUnbounded<PlaybackCommand>(new UnboundedChannelOptions { SingleReader = true });

    private readonly Task loop;
    // id is the bound endpoint's (if one exists)
    private readonly Func<(IWavePlayer Device, string? Id)> deviceFactory;

    private sealed record RebindCommand(string? DeviceId) : PlaybackCommand; // not part of public API

    private readonly DefaultDeviceWatcher? deviceWatcher;

    public FilePlayer() : this(DefaultDevice)
    {
        deviceWatcher = DefaultDeviceWatcher.TryStart(id => mailbox.Writer.TryWrite(new RebindCommand(id)));
    }

    // used for tests, to avoid playing real audio while running tests
    // (though it would be amusing to hear fake tones and such... once.)
    public FilePlayer(Func<IWavePlayer> deviceFactory) : this(() => (deviceFactory(), null)) { }

    private FilePlayer(Func<(IWavePlayer Device, string? Id)> deviceFactory)
    {
        this.deviceFactory = deviceFactory;
        loop = ProcessAsync();
    }

    private static (IWavePlayer Device, string? Id) DefaultDevice()
    {
        var player = EndpointPlayer.OnDefaultEndpoint();
        return (player, player.EndpointId);
    }

    public void Load(string path, TimeSpan position, bool playing, long playbackId = 0) =>
        mailbox.Writer.TryWrite(new LoadCommand(path, position, playing, playbackId));

    public void LoadBytes(string displayPath, byte[] audioData, TimeSpan position, bool playing, long playbackId = 0) =>
        mailbox.Writer.TryWrite(new LoadBytesCommand(displayPath, audioData, position, playing, playbackId));

    public void Stop() => mailbox.Writer.TryWrite(new StopCommand());
    public void Pause() => mailbox.Writer.TryWrite(new PauseCommand());
    public void Resume() => mailbox.Writer.TryWrite(new ResumeCommand());
    public void Volume(float volume) => mailbox.Writer.TryWrite(new VolumeCommand(volume));
    public void Seek(TimeSpan position) => mailbox.Writer.TryWrite(new SeekCommand(position));

    private EngineSnapshot published = new(PlaybackState.Stopped, null, null, null, DateTimeOffset.UtcNow);
    private long nextSequence;

    /// <summary>The last state published by the player.</summary>
    public EngineSnapshot Snapshot => Volatile.Read(ref published);

    public event EventHandler<EngineSnapshot>? OnUpdated;

    private void RaiseUpdated(EngineSnapshot snapshot)
    {
        try
        {
            OnUpdated?.Invoke(this, snapshot);
        }
        catch (Exception e)
        {
            Log.Error(e, "OnUpdated subscriber threw");
        }
    }

    private static PlaybackPosition ApplySeek(WaveStream reader, TimeSpan to)
    {
        reader.CurrentTime = to < TimeSpan.Zero ? TimeSpan.Zero : to > reader.TotalTime ? reader.TotalTime : to;
        return new PlaybackPosition(reader.CurrentTime, reader.TotalTime);
    }

    private EngineSnapshot Update(Func<EngineSnapshot, EngineSnapshot> transform)
    {
        while (true)
        {
            var current = Snapshot;
            var next = transform(current) with
            {
                Sequence = Interlocked.Increment(ref nextSequence),
            };
            if (ReferenceEquals(Interlocked.CompareExchange(ref published, next, current), current))
                return next;
        }
    }

    private void ReportPosition(long playbackId, PlaybackPosition position)
    {
        while (true)
        {
            var current = Snapshot;
            if (current.PlaybackId != playbackId || current.State == PlaybackState.Stopped)
                return;
            var next = current with
            {
                Position = position,
                ObservedAt = DateTimeOffset.UtcNow,
                Sequence = Interlocked.Increment(ref nextSequence),
            };
            if (ReferenceEquals(Interlocked.CompareExchange(ref published, next, current), current))
                return;
        }
    }

    private async Task Unload(IWavePlayer? device, WaveStream? reader, TaskCompletionSource? trackEnded, bool started)
    {
        Log.Debug("Unload enter (device={device}, started={started})", device is null ? "null" : "present", started);
        try
        {
            if (device is not null)
            {
                device.Stop();
                Log.Debug("Unload: Stop() returned, awaiting trackEnded");
                if (trackEnded is not null && started) await trackEnded.Task;
                Log.Debug("Unload: trackEnded done, disposing");
            }
        }
        catch (Exception e)
        {
            ReportError(e, "Playback error");
        } finally
        {
            device?.Dispose();
            reader?.Dispose();
        }
    }

    private async Task ProcessAsync()
    {
        IWavePlayer? device = null;
        WaveStream? reader = null;
        VolumeSampleProvider? volumeProvider = null;
        TaskCompletionSource? trackEnded = null;
        var deviceStarted = false; // whether Play() ever ran on the current device
        string? boundDeviceId = null;
        long? disconnectedAt = null; // reader position at the last device disconnect
        var volume = 1.0f;

        var next = mailbox.Reader.ReadAsync().AsTask();

        try
        {
            // Dispose() closes the mailbox, which will make `next` throw ChannelClosedException,
            // which breaks this loop - it's not truly infinite.
            while (true)
            {
                if (trackEnded is not null && await Task.WhenAny(next, trackEnded.Task) == trackEnded.Task)
                {
                    // Unplugged or reconfigured mid-track: carry on with the current default.
                    // Can't wait for the watcher here, a reconfigure doesn't change the default.
                    if (trackEnded.Task.Exception?.InnerException is AudioDeviceDisconnectedException
                        && reader is not null)
                    {
                        // No progress since the last disconnect: the replacement died before playing
                        // anything. Park instead of rebuilding.
                        var stalled = reader.Position == disconnectedAt;
                        disconnectedAt = reader.Position;
                        if (stalled)
                        {
                            await DropDevice();
                            Log.Warning("Replacement output device disconnected immediately; playback {playbackId} " +
                                        "parked until the default device changes", Snapshot.PlaybackId);
                        }
                        else
                        {
                            Log.Information("Output device disconnected; moving to the default device");
                            await Rebind();
                        }

                        continue;
                    }

                    var reason = trackEnded.Task.IsFaulted ? EndReason.Failed : EndReason.Finished;
                    var endedPlaybackId = Snapshot.PlaybackId;
                    Log.Debug("Playback ended ({reason})", reason);
                    await UnloadAndReset();
                    var terminal = Update(current => current with
                    {
                        State = PlaybackState.Stopped,
                        Path = null,
                        Position = null,
                        ObservedAt = DateTimeOffset.UtcNow,
                        TerminalReason = reason,
                    });
                    // The playback identity is captured before unload; Update preserves it.
                    if (terminal.PlaybackId == endedPlaybackId) RaiseUpdated(terminal);
                    continue;
                }

                PlaybackCommand cmd;
                try
                {
                    cmd = await next;
                }
                catch (ChannelClosedException)
                {
                    break;
                }

                next = mailbox.Reader.ReadAsync().AsTask();

                if (cmd is not VolumeCommand) // these are way too chatty
                    Log.Debug("cmd={cmd}  trackEnded={ended}", cmd,
                              trackEnded is null ? "null" : trackEnded.Task.Status.ToString());

                try
                {
                    switch (cmd)
                    {
                        case LoadCommand or LoadBytesCommand:
                        {
                            await UnloadAndReset();

                            var (path, startAt, playing, playbackId) = cmd switch
                            {
                                LoadCommand l => (l.Path, l.Position, l.Playing, l.PlaybackId),
                                LoadBytesCommand b => (b.DisplayPath, b.Position, b.Playing, b.PlaybackId),
                                _ => throw new InvalidOperationException(),
                            };

                            try
                            {
                                reader = cmd is LoadBytesCommand bytes
                                             ? AudioReaderFactory.OpenBytes(bytes.AudioData)
                                             : AudioReaderFactory.Open(path);
                                var initialPosition = ApplySeek(reader, startAt);

                                // audio data path is:
                                // decoder -> Volume -> progress provider -> device
                                volumeProvider = new VolumeSampleProvider(reader.ToSampleProvider()) { Volume = volume };
                                trackEnded = BuildDevice(out device, out boundDeviceId);
                                device!.Init(new ProgressProvider(volumeProvider.ToWaveProvider(), reader,
                                                                  position => ReportPosition(playbackId, position)));
                                MixerIdentity.TryApply();

                                PlaybackState committedState;
                                if (playing)
                                {
                                    device.Play();
                                    deviceStarted = true;
                                    committedState = PlaybackState.Playing;
                                }
                                else
                                    committedState = PlaybackState.Paused;

                                var updated = Update(current => new EngineSnapshot(
                                                         committedState, path, current.LastError, initialPosition,
                                                         DateTimeOffset.UtcNow, playbackId));
                                RaiseUpdated(updated);
                            }
                            catch (Exception e)
                            {
                                Abandon(e, "Load failed", playbackId);
                            }

                            break;
                        }

                        case RebindCommand r:
                            // Already there: a disconnect moved us before this notification arrived.
                            if (r.DeviceId is not null && r.DeviceId == boundDeviceId) break;
                            await Rebind();
                            break;

                        case ResumeCommand:
                            if (Snapshot.State == PlaybackState.Paused)
                            {
                                var parked = device is null;
                                if (!parked)
                                {
                                    device!.Play();
                                    deviceStarted = true;
                                }

                                var committed = Update(current => current with
                                {
                                    State = PlaybackState.Playing,
                                    ObservedAt = DateTimeOffset.UtcNow,
                                });
                                // Parked: resuming is another chance to find a device.
                                if (parked) await Rebind();
                                RaiseUpdated(committed);
                            }

                            break;

                        case PauseCommand:
                            if (Snapshot.State == PlaybackState.Playing)
                            {
                                device?.Pause();
                                var committed = Update(current => current with
                                {
                                    State = PlaybackState.Paused,
                                    ObservedAt = DateTimeOffset.UtcNow,
                                });
                                RaiseUpdated(committed);
                            }

                            break;

                        case StopCommand:
                            await UnloadAndReset();
                            var stopped = Update(current => current with
                            {
                                State = PlaybackState.Stopped,
                                Path = null,
                                Position = null,
                                ObservedAt = DateTimeOffset.UtcNow,
                                TerminalReason = null,
                            });
                            RaiseUpdated(stopped);
                            break;

                        case VolumeCommand v:
                            volume = Math.Clamp(v.Volume, 0f, 1f);
                            volumeProvider?.Volume = volume;
                            break;

                        case SeekCommand s:
                            if (reader is not null)
                            {
                                var position = ApplySeek(reader, s.Position);
                                Log.Debug("Seek -> {time}", reader.CurrentTime);
                                var committed = Update(current => current with
                                {
                                    Position = position,
                                    ObservedAt = DateTimeOffset.UtcNow,
                                });
                                RaiseUpdated(committed);
                            }

                            break;
                    }
                }
                catch (Exception e)
                {
                    ReportError(e, "Playback error");
                }
            }
        }
        catch (Exception e)
        {
            ReportError(e, "Music player crashed because of actor loop error");
        } finally
        {
            await UnloadAndReset();
        }

        return;

        // Stops and disposes the device only. The reader and volume provider stay.
        async Task DropDevice()
        {
            if (device is null) return;
            var old = device;
            var ended = trackEnded;
            var started = deviceStarted;
            device = null;
            trackEnded = null;
            deviceStarted = false;
            boundDeviceId = null;

            try
            {
                old.Stop();
                if (ended is not null && started) await ended.Task;
            }
            catch (AudioDeviceDisconnectedException)
            {
                // Expected when the device is already gone.
            }
            catch (Exception e)
            {
                ReportError(e, "Playback error");
            } finally
            {
                old.Dispose();
            }
        }

        // Moves the current playback to the default device. The reader keeps its position.
        // With no usable device the playback is parked: reader kept, no device, published state
        // unchanged, until a later rebind finds one. False if nothing was loaded.
        async Task<bool> Rebind()
        {
            if (reader is null || volumeProvider is null) return false;

            var playbackId = Snapshot.PlaybackId;
            var wasPlaying = Snapshot.State == PlaybackState.Playing;
            var wasParked = device is null;

            await DropDevice();

            try
            {
                trackEnded = BuildDevice(out device, out boundDeviceId);
                device!.Init(new ProgressProvider(volumeProvider.ToWaveProvider(), reader,
                                                  position => ReportPosition(playbackId, position)));
                MixerIdentity.TryApply();
                if (wasPlaying)
                {
                    device.Play();
                    deviceStarted = true;
                }

                if (wasParked) Log.Information("Output device found; parked playback {playbackId} continues", playbackId);
            }
            catch (Exception e)
            {
                device?.Dispose();
                device = null;
                trackEnded = null;
                deviceStarted = false;
                boundDeviceId = null;
                Log.Warning(e, "No usable output device; playback {playbackId} parked until the default device changes",
                            playbackId);
            }

            return true;
        }

        // Drops a half-built playback and publishes it as failed.
        void Abandon(Exception e, string context, long playbackId)
        {
            ReportError(e, context);
            device?.Dispose();
            device = null;
            reader?.Dispose();
            reader = null;
            trackEnded = null;
            volumeProvider = null;
            deviceStarted = false;
            boundDeviceId = null;
            disconnectedAt = null;
            var terminal = Update(current => new EngineSnapshot(
                                      PlaybackState.Stopped, null, current.LastError, null,
                                      DateTimeOffset.UtcNow, playbackId,
                                      TerminalReason: EndReason.Failed));
            RaiseUpdated(terminal);
        }

        async Task UnloadAndReset()
        {
            await Unload(device, reader, trackEnded, deviceStarted);
            device = null;
            reader = null;
            trackEnded = null;
            volumeProvider = null;
            deviceStarted = false;
            boundDeviceId = null;
            disconnectedAt = null;
        }
    }

    private TaskCompletionSource BuildDevice(out IWavePlayer? device, out string? deviceId)
    {
        device = null;
        deviceId = null;
        (device, deviceId) = deviceFactory();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        device.PlaybackStopped += (_, e) =>
        {
            Log.Debug("PlaybackStopped (ex={message})", e.Exception?.Message ?? "none");
            if (e.Exception is not null) ended.TrySetException(e.Exception);
            else ended.TrySetResult();
        };
        return ended;
    }

    private void ReportError(Exception e, string context)
    {
        Log.Error(e, "{context}", context);
        Update(current => current with
        {
            LastError = $"{context}: {e.Message}",
            ObservedAt = DateTimeOffset.UtcNow,
        });
    }

    public async ValueTask DisposeAsync()
    {
        deviceWatcher?.Dispose();
        mailbox.Writer.Complete();
        await loop;
    }
}
