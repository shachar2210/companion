using Companion.Core.Protocol;
using Companion.Core.Screen;

namespace Companion.Host.Tests;

/// <summary>
/// M2.1: <see cref="ScreenPreviewSession"/> with a channel whose part sends the test releases one at a time, so the
/// moments between parts are deterministic (on a real socket they race the network).
/// </summary>
public sealed class ScreenPreviewSessionTests
{
    [Theory]
    [InlineData("switch off", "disabled")]
    [InlineData("close", "stopped")]
    [InlineData("session end", null)]
    public async Task A_picture_stops_between_two_parts(string how, string? refusal)
    {
        var access = new ScreenAccess(enabled: true);
        var screen = new FakeScreenCapture { Jpeg = new byte[ScreenProtocol.PartBytes * 5] };
        using var service = new ScreenPreviewService(screen, access);
        var channel = new GatedChannel();
        var session = new ScreenPreviewSession(service, channel, () => "Phone");

        await session.OnOpenAsync();
        await session.OnCaptureAsync(new ScreenCaptureMessage(4, 0));
        channel.Release(2); // The header is out, and two parts.
        await Eventually.TrueAsync(() => channel.Parts == 2 && channel.Waiting, "two parts sent, the third waiting");

        switch (how)
        {
            case "switch off":
                access.Enabled = false;
                break;
            case "close":
                await session.OnCloseAsync();
                break;
            default:
                session.Abort();
                break;
        }

        channel.Release(5);
        await Eventually.TrueAsync(() => !session.Busy, "the capture to finish");
        if (refusal is not null)
        {
            // The refusal goes out just after the capture stops counting as busy: wait for it, not for the flag.
            await Eventually.TrueAsync(() => { lock (channel.Refusals) { return channel.Refusals.Any(r => r.Id == 4); } }, "the refusal");
        }

        Assert.InRange(channel.Parts, 2, 3); // The part already being sent may complete; none after it.
        Assert.Equal(refusal, channel.Refusals.SingleOrDefault(r => r.Id == 4)?.Error);
        Assert.Null(service.Viewer);
    }

    /// <summary>Records what the session sends; each part waits until the test releases it.</summary>
    private sealed class GatedChannel : IScreenChannel
    {
        private readonly SemaphoreSlim _gate = new(0);
        private int _sent;
        private volatile bool _waiting;

        public int Parts => Volatile.Read(ref _sent);

        public bool Waiting => _waiting;

        public List<ScreenRefusedMessage> Refusals { get; } = [];

        public void Release(int count) => _gate.Release(count);

        public Task SendStateAsync(ScreenStateMessage state) => Task.CompletedTask;

        public Task SendFrameAsync(ScreenFrameMessage frame) => Task.CompletedTask;

        public async Task SendPartAsync(ReadOnlyMemory<byte> part)
        {
            _waiting = true;
            await _gate.WaitAsync(TimeSpan.FromSeconds(10));
            _waiting = false;
            Interlocked.Increment(ref _sent);
        }

        public Task EnterBinaryAsync() => Task.CompletedTask;

        public void ExitBinary()
        {
        }

        public Task SendLiveStateAsync(LiveStateMessage state) => Task.CompletedTask;

        public Task SendLiveFrameAsync(LiveFrameMessage frame) => Task.CompletedTask;

        public Task SendLiveStatsAsync(LiveStatsMessage stats) => Task.CompletedTask;

        public Task SendRefusedAsync(ScreenRefusedMessage refused)
        {
            lock (Refusals)
            {
                Refusals.Add(refused);
            }

            return Task.CompletedTask;
        }
    }
}
