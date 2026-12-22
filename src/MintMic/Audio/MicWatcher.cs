using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MintMic.Audio;

/// <summary>
/// Listens for Windows audio events instead of polling: mics plugged in or removed, and the
/// current mic being muted from anywhere (Windows settings, a headset button, our hotkey).
/// Events arrive on the UI thread, at most a few per second.
/// </summary>
public sealed class MicWatcher : IMMNotificationClient, IDisposable
{
    readonly Dispatcher _ui;
    readonly MMDeviceEnumerator _enumerator = new();
    readonly DispatcherTimer _settle;
    MMDevice? _watched;
    string? _watchedId;
    bool _disposed;

    /// <summary>The set of capture devices changed. Fired once things settle (devices arrive in bursts).</summary>
    public event Action? DevicesChanged;

    /// <summary>The watched mic was muted or unmuted.</summary>
    public event Action<bool>? MuteChanged;

    public MicWatcher(Dispatcher ui)
    {
        _ui = ui;
        _settle = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(600) };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            DevicesChanged?.Invoke();
        };
        _enumerator.RegisterEndpointNotificationCallback(this);
    }

    /// <summary>Follows mute changes on this mic (null to stop).</summary>
    public void Watch(string? micId)
    {
        if (_disposed || micId == _watchedId && _watched is not null) return;
        Unwatch();
        _watchedId = micId;
        if (micId is null) return;
        try
        {
            var d = _enumerator.GetDevice(micId);
            if (d.State != DeviceState.Active)
            {
                d.Dispose();
                return;
            }
            d.AudioEndpointVolume.OnVolumeNotification += OnVolume;
            _watched = d;
        }
        catch
        {
            // Unplugged or not a capture device any more: DevicesChanged will bring us back.
        }
    }

    void Unwatch()
    {
        if (_watched is null) return;
        try { _watched.AudioEndpointVolume.OnVolumeNotification -= OnVolume; } catch { }
        _watched.Dispose();
        _watched = null;
    }

    bool? _lastMute;

    void OnVolume(AudioVolumeNotificationData data)
    {
        bool muted = data.Muted;
        _ui.BeginInvoke(() =>
        {
            if (_lastMute == muted) return; // volume moves also land here
            _lastMute = muted;
            MuteChanged?.Invoke(muted);
        });
    }

    void Changed() => _ui.BeginInvoke(() =>
    {
        if (_disposed) return;
        _settle.Stop();
        _settle.Start();
    });

    // IMMNotificationClient: called on a Windows audio thread. Only capture devices matter, but the
    // flow isn't part of every callback, so any change just schedules one settled re-check.
    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => Changed();
    public void OnDeviceAdded(string pwstrDeviceId) => Changed();
    public void OnDeviceRemoved(string deviceId) => Changed();
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Capture) Changed();
    }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settle.Stop();
        try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
        Unwatch();
        _enumerator.Dispose();
    }
}
