using System.Runtime.InteropServices;
using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Native.Audio;
using Diduny.Win.Native.Shell;

namespace Diduny.Win.Native.Tests;

/// <summary>Meeting capture (spec 03 sections 3.2, 3.3 and 3.6): the loopback clock, float output, power reports, and
/// a real loopback capture.</summary>
public sealed class MeetingCaptureTests
{
    private const long Second = LoopbackClock.TicksPerSecond;
    private const long Ms = Second / 1000;

    [Fact]
    public void Contiguous_packets_need_no_fill()
    {
        var clock = new LoopbackClock(startTicks: 5 * Second, toleranceTicks: 20 * Ms);
        for (var i = 0; i < 100; i++)
        {
            // 480 frames at 48 kHz = 10 ms, with 1 ms of timestamp jitter.
            var jitter = (i % 2 == 0 ? 1 : -1) * Ms;
            Assert.Equal(default, clock.Place((5 * Second) + (i * 10 * Ms) + jitter, 480, 48000));
            clock.Advance(480, 48000);
        }

        Assert.Equal(1.0, clock.WrittenSeconds, 6);
    }

    [Fact]
    public void A_gap_between_packets_is_filled_from_the_packet_time()
    {
        var clock = new LoopbackClock(0, 20 * Ms);
        clock.Advance(48000, 48000);
        // The next packet starts 2.5 s after the start: 1.5 s of nothing played.
        Assert.Equal(new PacketPlacement(72000, 0), clock.Place(25 * Second / 10, 480, 48000));
    }

    [Fact]
    public void A_packet_inside_already_written_time_drops_the_overlap()
    {
        var clock = new LoopbackClock(0, 20 * Ms);
        clock.Advance(48000, 48000);
        Assert.Equal(new PacketPlacement(0, 2400), clock.Place(950 * Ms, 4800, 48000));
        Assert.Equal(new PacketPlacement(0, 480), clock.Place(500 * Ms, 480, 48000));
    }

    [Fact]
    public void A_clock_jump_writes_no_zeros_and_is_counted()
    {
        var clock = new LoopbackClock(0, 20 * Ms);
        Assert.Equal(default, clock.Place(11 * Second, 480, 48000));
        Assert.Equal(default, clock.Place(-11 * Second, 480, 48000));
        Assert.Equal(2, clock.ClockAnomalies);
    }

    [Fact]
    public void Catch_up_follows_the_wall_clock_minus_the_slack()
    {
        var clock = new LoopbackClock(100 * Second, 20 * Ms);
        Assert.Equal(0, clock.CatchUp(100 * Second, 50 * Ms, 48000));
        var fill = clock.CatchUp(103 * Second, 50 * Ms, 48000);
        Assert.Equal(141600, fill);
        clock.Advance(fill, 48000);
        Assert.Equal(0, clock.CatchUp(103 * Second, 50 * Ms, 48000));
        Assert.Equal(2400, clock.CatchUp(103 * Second, 0, 48000));
    }

    [Fact]
    public void The_clock_keeps_time_across_a_rate_change()
    {
        var clock = new LoopbackClock(0, 20 * Ms);
        clock.Advance(48000, 48000);
        clock.Advance(44100, 44100);
        Assert.Equal(2.0, clock.WrittenSeconds, 6);
        Assert.Equal(44100, clock.CatchUp(3 * Second, 0, 44100));
    }

    [Fact]
    public void Pcm16_becomes_float_in_minus_one_to_one()
    {
        Assert.Equal([0f, 0.5f, -1f, 32767f / 32768f], Pcm16ToFloat.Convert([0, 16384, short.MinValue, short.MaxValue]));
    }

    [Fact]
    public void A_48k_stereo_tone_becomes_16k_mono_float()
    {
        var resampler = new Mono16kResampler(48000, 2);
        var input = new float[48000 * 2];
        for (var i = 0; i < 48000; i++)
        {
            var v = 0.5f * MathF.Sin(2 * MathF.PI * 440 * i / 48000);
            input[2 * i] = v;
            input[(2 * i) + 1] = v;
        }

        var output = Pcm16ToFloat.Convert([.. resampler.Process(input), .. resampler.Flush()]);
        Assert.InRange(output.Length, 15990, 16010);
        var middle = output.AsSpan(1000, 14000);
        Assert.InRange(Rms(middle), 0.33, 0.38); // 0.5 / sqrt(2)
        Assert.InRange(middle.ToArray().Max(), 0.48f, 0.52f);
    }

    [Fact]
    public void One_suspend_per_sleep_although_both_paths_report_it()
    {
        var gate = new SuspendResumeGate();
        var suspends = 0;
        var resumes = 0;
        Assert.False(gate.Resume(() => resumes++));
        Assert.True(gate.Suspend(() => suspends++));
        Assert.False(gate.Suspend(() => suspends++));
        Assert.True(gate.Resume(() => resumes++));
        Assert.False(gate.Resume(() => resumes++));
        Assert.True(gate.Suspend(() => suspends++));
        Assert.Equal(2, suspends);
        Assert.Equal(1, resumes);
    }

    [Fact]
    public async Task A_second_suspend_report_waits_for_the_first_flush()
    {
        var gate = new SuspendResumeGate();
        using var inFlush = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var first = Task.Run(
            () => gate.Suspend(() =>
            {
                inFlush.Set();
                release.Wait(TestContext.Current.CancellationToken);
            }),
            TestContext.Current.CancellationToken);
        inFlush.Wait(TestContext.Current.CancellationToken);
        var second = Task.Run(() => gate.Suspend(() => { }), TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(second.IsCompleted);
        release.Set();
        Assert.True(await first);
        Assert.False(await second);
    }

    [Fact]
    public void Power_events_raise_once_from_the_window_and_the_callback()
    {
        using var power = new PowerEvents();
        var suspends = 0;
        var resumes = 0;
        power.Suspending += () => suspends++;
        power.Resumed += () => resumes++;
        Assert.NotEqual(0, power.WindowHandle);

        SendMessageW(power.WindowHandle, WmPowerBroadcast, (nint)PbtApmSuspend, 0);
        power.Report(PbtApmSuspend, "callback");
        SendMessageW(power.WindowHandle, WmPowerBroadcast, (nint)PbtApmSuspend, 0);
        Assert.Equal(1, suspends);

        power.Report(PbtApmResumeAutomatic, "callback");
        SendMessageW(power.WindowHandle, WmPowerBroadcast, (nint)PbtApmResumeSuspend, 0);
        Assert.Equal(1, resumes);
    }

    [Fact]
    public void Access_denied_is_found_in_the_inner_exceptions()
    {
        Assert.True(WasapiMeetingMicSource.IsAccessDenied(new MicUnavailableException("x", new UnauthorizedAccessException())));
        Assert.False(WasapiMeetingMicSource.IsAccessDenied(new MicUnavailableException("x", new InvalidOperationException())));
    }

    [Fact]
    public async Task Loopback_output_follows_the_wall_clock()
    {
        var samples = await CaptureLoopback(TimeSpan.FromSeconds(3));
        Assert.InRange(samples, 48000 * 0.95, 48000 * 1.05);
    }

    private static async Task<long> CaptureLoopback(TimeSpan duration)
    {
        using var source = new WasapiLoopbackSource();
        var blocks = new List<float[]>();
        source.Block += b =>
        {
            lock (blocks)
            {
                blocks.Add(b.Samples);
            }
        };
        try
        {
            await source.StartAsync(TestContext.Current.CancellationToken);
        }
        catch (COMException ex)
        {
            Assert.Skip($"no render device (0x{ex.HResult:X8})");
        }

        await Task.Delay(duration, TestContext.Current.CancellationToken);
        await source.StopAsync();
        lock (blocks)
        {
            return blocks.Sum(b => (long)b.Length);
        }
    }

    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (var s in samples)
        {
            sum += s * s;
        }

        return samples.Length == 0 ? 0 : Math.Sqrt(sum / samples.Length);
    }

    private const uint WmPowerBroadcast = 0x0218;
    private const uint PbtApmSuspend = 4;
    private const uint PbtApmResumeSuspend = 7;
    private const uint PbtApmResumeAutomatic = 18;

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
