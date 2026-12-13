using System.Runtime.InteropServices;
using Illuminase.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Illuminase.Audio;

/// <summary>
/// Captures the audio Windows is currently playing, via WASAPI loopback on the default
/// render endpoint.
///
/// <b>The microphone is never opened.</b> This class only ever constructs
/// <see cref="WasapiLoopbackCapture"/>, which attaches to an output device. There is no
/// code path here that can reach a capture endpoint, so the microphone-in-use indicator
/// never appears and no permission prompt is required. That is a structural guarantee, not
/// a policy - see docs/PRIVACY.md.
///
/// Audio never leaves this process: samples are downmixed into a fixed-size ring buffer
/// that is continuously overwritten, and nothing is ever written to disk or to a socket.
/// </summary>
public sealed class SystemAudioCapture : IDisposable
{
    private readonly AudioRingBuffer _buffer;
    private readonly Lock _gate = new();

    private WasapiLoopbackCapture? _capture;
    private MMDeviceEnumerator? _enumerator;
    private DeviceNotificationClient? _notificationClient;
    private Timer? _restartTimer;

    private bool _disposed;
    private bool _running;

    public int SampleRate { get; private set; } = 48000;

    /// <summary>Friendly name of the endpoint being captured, for the settings UI.</summary>
    public string? DeviceName { get; private set; }

    /// <summary>
    /// False when there is no usable render endpoint. The UI reports this honestly rather
    /// than showing music sync as working when there is nothing to listen to.
    /// </summary>
    public bool IsCapturing { get; private set; }

    /// <summary>Raised when capture starts, stops, or moves to a different device.</summary>
    public event Action? StateChanged;

    public SystemAudioCapture(AudioRingBuffer buffer)
    {
        _buffer = buffer;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _running) return;
            _running = true;

            try
            {
                _enumerator = new MMDeviceEnumerator();
                _notificationClient = new DeviceNotificationClient(this);
                _enumerator.RegisterEndpointNotificationCallback(_notificationClient);
            }
            catch (Exception ex)
            {
                // Without notifications we still capture; we just will not follow the user
                // switching to Bluetooth headphones until the next restart.
                Log.Warn("Could not register for audio device notifications.", ex);
            }

            StartCaptureLocked();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _running = false;
            StopCaptureLocked();
        }
    }

    private void StartCaptureLocked()
    {
        StopCaptureLocked();
        if (!_running || _disposed) return;

        try
        {
            using var enumerator = new MMDeviceEnumerator();

            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console))
            {
                // No speakers, no headphones, nothing. Perfectly normal on a machine with
                // audio disabled; the lighting simply runs in its idle mode.
                Log.Info("No default audio render endpoint; music sync is idle.");
                IsCapturing = false;
                DeviceName = null;
                StateChanged?.Invoke();
                return;
            }

            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
            DeviceName = device.FriendlyName;

            var capture = new WasapiLoopbackCapture(device);
            SampleRate = capture.WaveFormat.SampleRate;

            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;

            capture.StartRecording();
            _capture = capture;
            IsCapturing = true;

            Log.Info($"System audio capture started on \"{DeviceName}\" " +
                     $"({SampleRate} Hz, {capture.WaveFormat.Channels} ch, " +
                     $"{capture.WaveFormat.BitsPerSample}-bit {capture.WaveFormat.Encoding}).");
        }
        catch (Exception ex)
        {
            Log.Error("Failed to start system audio capture; will retry on the next device change.", ex);
            IsCapturing = false;
            DeviceName = null;
            ScheduleRestart(3000);
        }

        StateChanged?.Invoke();
    }

    private void StopCaptureLocked()
    {
        if (_capture is null) return;

        try
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            _capture.StopRecording();
            _capture.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Error while stopping audio capture.", ex);
        }
        finally
        {
            _capture = null;
            IsCapturing = false;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded == 0) return;

        try
        {
            var format = _capture?.WaveFormat;
            if (format is null) return;

            // WASAPI loopback normally hands over 32-bit IEEE float. The 16-bit PCM branch
            // exists because some virtual audio devices report otherwise, and a silent
            // failure there would look like "music sync just does not work" on that machine.
            if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
                WriteFloatSamples(e.Buffer, e.BytesRecorded, format.Channels);
            else if (format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 16)
                WritePcm16Samples(e.Buffer, e.BytesRecorded, format.Channels);
            else
                Log.Warn($"Unsupported loopback format: {format.Encoding} {format.BitsPerSample}-bit.");
        }
        catch (Exception ex)
        {
            Log.Warn("Error handling captured audio.", ex);
        }
    }

    private void WriteFloatSamples(byte[] bytes, int byteCount, int channels)
    {
        var floats = MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, byteCount));
        var frames = floats.Length / channels;
        if (frames == 0) return;

        Span<float> mono = frames <= 4096 ? stackalloc float[frames] : new float[frames];

        for (var f = 0; f < frames; f++)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++) sum += floats[f * channels + c];
            mono[f] = sum / channels;
        }

        _buffer.Write(mono);
    }

    private void WritePcm16Samples(byte[] bytes, int byteCount, int channels)
    {
        var shorts = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, byteCount));
        var frames = shorts.Length / channels;
        if (frames == 0) return;

        Span<float> mono = frames <= 4096 ? stackalloc float[frames] : new float[frames];

        for (var f = 0; f < frames; f++)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++) sum += shorts[f * channels + c] / 32768f;
            mono[f] = sum / channels;
        }

        _buffer.Write(mono);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
            Log.Warn("Audio capture stopped unexpectedly.", e.Exception);

        // Do not restart synchronously from the callback: NAudio is still inside its own
        // teardown at this point.
        if (_running) ScheduleRestart(400);
    }

    /// <summary>
    /// Restarts capture after a delay, coalescing repeats. Device changes arrive as a burst
    /// of several notifications, and reacting to each one would thrash the audio engine.
    /// </summary>
    private void ScheduleRestart(int delayMs)
    {
        lock (_gate)
        {
            _restartTimer?.Dispose();
            _restartTimer = new Timer(_ =>
            {
                lock (_gate)
                {
                    if (!_running || _disposed) return;
                    _buffer.Clear();
                    StartCaptureLocked();
                }
            }, null, delayMs, Timeout.Infinite);
        }
    }

    private void OnDefaultDeviceChanged()
    {
        Log.Info("Default audio device changed; restarting capture.");
        ScheduleRestart(300);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;

            _restartTimer?.Dispose();
            _restartTimer = null;

            StopCaptureLocked();

            try
            {
                if (_enumerator is not null && _notificationClient is not null)
                    _enumerator.UnregisterEndpointNotificationCallback(_notificationClient);
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to unregister audio device notifications.", ex);
            }

            _enumerator?.Dispose();
            _enumerator = null;
            _notificationClient = null;
        }
    }

    /// <summary>
    /// Listens for endpoint changes so that switching to Bluetooth headphones mid-track
    /// keeps the lighting reacting instead of silently freezing.
    /// </summary>
    private sealed class DeviceNotificationClient(SystemAudioCapture owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Console) owner.OnDefaultDeviceChanged();
        }

        public void OnDeviceAdded(string deviceId) { }

        public void OnDeviceRemoved(string deviceId)
        {
            // The removed device may be the one being captured; a restart re-resolves the
            // default endpoint and is cheap enough to do unconditionally.
            owner.ScheduleRestart(300);
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
            => owner.ScheduleRestart(500);

        public void OnPropertyValueChanged(string deviceId, PropertyKey propertyKey) { }
    }
}
