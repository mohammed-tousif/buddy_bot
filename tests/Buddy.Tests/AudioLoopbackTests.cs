using System.Collections.Concurrent;
using Buddy.Audio;
using Buddy.Core.Audio;

namespace Buddy.Tests;

public sealed class AudioLoopbackTests
{
    [Fact]
    public async Task Default_loopback_waits_for_an_endpoint_and_follows_windows_device_changes()
    {
        var endpoints = new FakeEndpoints();
        using var service = new AudioLoopback(() => endpoints);
        var faults = new ConcurrentQueue<Exception?>();
        var packets = new ConcurrentQueue<byte>();
        service.Faulted += faults.Enqueue;
        service.DataAvailable += (data, _) => packets.Enqueue(data[0]);

        service.Start(null);
        Assert.Single(faults);
        Assert.Empty(endpoints.Streams);
        endpoints.SetDefault("speakers");
        await Wait.Until(() => endpoints.IsStarted("speakers"));
        var speakers = endpoints.Streams["speakers"];
        speakers.Emit(1);

        endpoints.SetDefault("headphones");
        await Wait.Until(() => endpoints.IsStarted("headphones"));
        var headphones = endpoints.Streams["headphones"];
        Assert.False(speakers.Started);
        speakers.Fail(); // A late event from the retired recorder must not close the replacement.
        speakers.Emit(2);
        headphones.Emit(3);
        Assert.Equal([1, 3], packets.Select(b => (int)b));

        endpoints.SetDefault(null);
        await Wait.Until(() => faults.Count == 2);
        Assert.False(headphones.Started);
        service.Stop();
        Assert.True(endpoints.Disposed);
    }

    [Fact]
    public async Task A_missing_explicit_endpoint_waits_without_capturing_the_default_device()
    {
        var endpoints = new FakeEndpoints();
        endpoints.SetDefault("built-in");
        using var service = new AudioLoopback(() => endpoints);
        int faults = 0;
        service.Faulted += _ => Interlocked.Increment(ref faults);

        service.Start("usb");
        Assert.Equal(1, faults);
        Assert.Empty(endpoints.Streams);
        endpoints.EnableExplicit("usb");
        await Wait.Until(() => endpoints.IsStarted("usb"));
        Assert.False(endpoints.Streams.ContainsKey("built-in"));
    }

    [Fact]
    public void Loopback_without_a_Windows_audio_service_reports_unavailability_instead_of_throwing()
    {
        var failure = new InvalidOperationException("Audio service unavailable");
        using var service = new AudioLoopback(() => throw failure);
        Exception? reported = null;
        service.Faulted += error => reported = error;

        service.Start(null);
        Assert.Same(failure, reported);
        service.Stop();
    }

    private sealed class FakeEndpoints : ILoopbackEndpoints
    {
        private volatile string? _defaultDevice;
        private volatile string? _availableExplicitDevice;
        public bool Disposed { get; private set; }
        public event Action? Changed;
        public ConcurrentDictionary<string, FakeCapture> Streams { get; } = new();

        public string? Resolve(string? requestedId) => requestedId is null ? _defaultDevice
            : requestedId == _availableExplicitDevice ? requestedId : null;

        public IAudioCaptureStream Open(string endpointId) => Streams[endpointId] = new FakeCapture();
        public bool IsStarted(string id) => Streams.TryGetValue(id, out var capture) && capture.Started;

        public void SetDefault(string? id)
        {
            _defaultDevice = id;
            Changed?.Invoke();
        }

        public void EnableExplicit(string id)
        {
            _availableExplicitDevice = id;
            Changed?.Invoke();
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeCapture : IAudioCaptureStream
    {
        private volatile bool _started;
        public bool Started => _started;
        public event RawAudioHandler? DataAvailable;
        public event Action<Exception?>? Faulted;
        public void Start() => _started = true;
        public void Dispose() => _started = false;
        public void Emit(byte value) => DataAvailable?.Invoke([value, 0], new AudioFormatInfo(16000, 1, 16, false));
        public void Fail() => Faulted?.Invoke(new IOException("Endpoint invalidated"));
    }
}
