using System.Runtime.InteropServices.Marshalling;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Serilog;

namespace Pulsar.AudioHost.Playback;

/// <summary>
/// Calls <c>onChanged</c> with the new endpoint id (null if none) when the default playback device changes.
/// Callbacks arrive on a COM thread: the handler must not block or call audio APIs.
/// </summary>
[GeneratedComClass]
internal sealed partial class DefaultDeviceWatcher : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator enumerator = new();
    private readonly Action<string?> onChanged;

    private DefaultDeviceWatcher(Action<string?> onChanged) => this.onChanged = onChanged;

    /// <summary>Returns null if notifications are unavailable; playback still works without them.</summary>
    public static DefaultDeviceWatcher? TryStart(Action<string?> onChanged)
    {
        DefaultDeviceWatcher? watcher = null;
        try
        {
            watcher = new DefaultDeviceWatcher(onChanged);
            var hr = watcher.enumerator.RegisterEndpointNotificationCallback(watcher);
            if (hr >= 0) return watcher;
            Log.Warning("Could not watch for default device changes (hr=0x{hr:X8})", hr);
        }
        catch (Exception e)
        {
            Log.Warning(e, "Could not watch for default device changes");
        }

        watcher?.enumerator.Dispose();
        return null;
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        // Same endpoint selection as WasapiPlayerBuilder's default (Render/Console).
        // Fires once per role, so filtering also collapses the burst into one call.
        if (flow != DataFlow.Render || role != Role.Console) return;
        try
        {
            onChanged(defaultDeviceId);
        }
        catch (Exception e)
        {
            Log.Error(e, "Default device change handler threw");
        }
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        try
        {
            enumerator.UnregisterEndpointNotificationCallback(this);
        }
        catch (Exception e)
        {
            Log.Debug("Could not unregister default device watcher: {message}", e.Message);
        }

        enumerator.Dispose();
    }
}
