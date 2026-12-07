using System.Diagnostics;
using Diduny.Win.Core.PasteMark;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Input.Typing;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Diduny.Win.Native.Tests;

/// <summary>P8 S3, the Windows input side of the typing engine (spec 13 sections 2.1, 6, 9).</summary>
public sealed class TypingInputTests
{
    // US scan codes of the letters the tests type.
    private static readonly Dictionary<char, ushort> Scan = new()
    {
        ['g'] = 0x22,
        ['h'] = 0x23,
        ['b'] = 0x30,
        ['d'] = 0x20,
        ['s'] = 0x1F,
        ['n'] = 0x31,
        ['`'] = 0x29,
        ['z'] = 0x2C,
        ['m'] = 0x32,
        ['c'] = 0x2E,
        ['t'] = 0x14,
        ['e'] = 0x12,
        ['a'] = 0x1E,
        [' '] = 0x39,
    };

    private static RawKeyEvent Raw(uint vk, uint scan, bool down, bool injected = false, nuint extra = 0, bool extended = false) =>
        new(vk, scan, down, extended, injected, extra, 1.0);

    private static RawKeyEvent Letter(char c, bool down = true) => Raw(char.ToUpperInvariant(c), Scan[c], down);

    private static TypingKeySource Source(List<INPUT[]>? sent = null) =>
        new(new TypingInputRing()) { Enabled = true, SendInputs = inputs => { sent?.Add(inputs); return (uint)inputs.Length; } };

    private static string? InstalledLayout(string suffix) =>
        KeyboardLayouts.Ordered().FirstOrDefault(id => id.EndsWith(suffix, StringComparison.Ordinal));

    private static string TypeOn(string layoutId, string keys)
    {
        var text = KeyText.ForInstalledLayouts();
        var hkl = KeyboardLayouts.Handle(layoutId);
        var result = string.Empty;
        foreach (var c in keys)
        {
            var e = new TypingKeyEvent(TypingInputKind.KeyDown, Scan[c], 0, HookModifiers.None, hkl, 0, 0);
            result += text.Translate(e).Text;
        }

        return result;
    }

    // --- Step 2: key text through KeyboardLayoutMap ------------------------------------------------------------

    [Fact]
    public void Scan_codes_for_ghbdsn_type_ghbdsn_on_US()
    {
        var us = InstalledLayout("04090409") ?? InstalledLayout("0409");
        if (us is null)
        {
            Assert.Skip("en-US layout is not installed.");
        }

        Assert.Equal("ghbdsn", TypeOn(us!, "ghbdsn"));
    }

    [Fact]
    public void Scan_codes_type_pyat_with_apostrophe_on_Ukrainian_enhanced()
    {
        // 00020422 is a layout id, not the HKL: its HKL has a device half other than 0x0422.
        var uk = KeyboardLayouts.Ordered().FirstOrDefault(id => id.EndsWith("0422", StringComparison.Ordinal) && !id.EndsWith("04220422", StringComparison.Ordinal));
        if (uk is null)
        {
            Assert.Skip("Ukrainian (Enhanced) layout is not installed.");
        }

        Assert.Equal("п'ять", TypeOn(uk!, "g`znm"));
        Assert.Equal("привіт", TypeOn(uk!, "ghbdsn"));
    }

    private static readonly KeyboardLayoutMap FakeMap = KeyboardLayoutMap.Build(
        [0x10, 0x11, 0x12, 0x1A, 0x1E, 0x39],
        stroke => (stroke.ScanCode, stroke.Shift, stroke.AltGr) switch
        {
            (0x10, false, false) => new KeyOutput("q"),
            (0x10, true, false) => new KeyOutput("Q"),
            (0x10, false, true) => new KeyOutput("@"),
            (0x11, false, false) => new KeyOutput("1"),
            (0x11, true, false) => new KeyOutput("!"),
            (0x12, false, false) => new KeyOutput("e"),
            (0x12, true, false) => new KeyOutput("E"),
            (0x1A, false, false) => new KeyOutput("´", IsDead: true),
            (0x1E, false, false) => new KeyOutput("a"),
            (0x39, _, false) => new KeyOutput(" "),
            _ => null,
        },
        (dead, next) => (dead.ScanCode, next.ScanCode, next.Shift) switch
        {
            (0x1A, 0x12, false) => "é",
            (0x1A, 0x12, true) => "É",
            (0x1A, 0x39, _) => "´",
            _ => null,
        });

    private static (string Text, TypingKeyRole Role) Fake(KeyText text, ushort scan, HookModifiers mods = HookModifiers.None, ushort vk = 0) =>
        text.Translate(new TypingKeyEvent(TypingInputKind.KeyDown, scan, vk, mods, 1, 0, 0));

    [Fact]
    public void Dead_key_then_letter_gives_the_composition_and_dead_key_then_space_the_accent()
    {
        var text = new KeyText(_ => FakeMap);
        Assert.Equal((string.Empty, TypingKeyRole.DeadKey), Fake(text, 0x1A));
        Assert.Equal(("é", TypingKeyRole.Text), Fake(text, 0x12));
        Assert.Equal((string.Empty, TypingKeyRole.DeadKey), Fake(text, 0x1A));
        Assert.Equal(("É", TypingKeyRole.Text), Fake(text, 0x12, HookModifiers.Shift));
        Fake(text, 0x1A);
        Assert.Equal(("´", TypingKeyRole.Text), Fake(text, 0x39));
        Assert.Equal((" ", TypingKeyRole.Boundary), Fake(text, 0x39));
    }

    [Fact]
    public void Caps_Lock_inverts_shift_for_letters_only_and_AltGr_types_the_third_level()
    {
        var text = new KeyText(_ => FakeMap);
        Assert.Equal("Q", Fake(text, 0x10, HookModifiers.CapsLock).Text);
        Assert.Equal("q", Fake(text, 0x10, HookModifiers.CapsLock | HookModifiers.Shift).Text);
        Assert.Equal("1", Fake(text, 0x11, HookModifiers.CapsLock).Text);
        Assert.Equal("@", Fake(text, 0x10, HookModifiers.AltGr).Text);
    }

    [Fact]
    public void Roles_follow_the_Mac_processEvent_branches()
    {
        var text = new KeyText(_ => FakeMap);
        Assert.Equal(TypingKeyRole.Chord, Fake(text, 0x10, HookModifiers.Ctrl).Role);
        Assert.Equal(TypingKeyRole.Chord, Fake(text, 0x10, HookModifiers.Win).Role);
        Assert.Equal(TypingKeyRole.Chord, Fake(text, 0x10, HookModifiers.Alt).Role);
        Assert.Equal(TypingKeyRole.Text, Fake(text, 0x10, HookModifiers.AltGr).Role);
        Assert.Equal(TypingKeyRole.Backspace, Fake(text, 0x0E, vk: 0x08).Role);
        Assert.Equal(TypingKeyRole.ForwardDelete, Fake(text, 0xE053, vk: 0x2E).Role);
        Assert.Equal(TypingKeyRole.Reset, Fake(text, 0xE04B, vk: 0x25).Role);
        Assert.Equal(TypingKeyRole.Reset, Fake(text, 0x01, vk: 0x1B).Role);
        Assert.Equal(TypingKeyRole.Reset, Fake(text, 0xE047, vk: 0x24).Role);
        Assert.Equal(("\r", TypingKeyRole.Boundary), Fake(text, 0x1C, vk: 0x0D));
        Assert.Equal(("\r", TypingKeyRole.Boundary), Fake(text, 0xE01C, vk: 0x0D));
        Assert.Equal(("\t", TypingKeyRole.Boundary), Fake(text, 0x0F, vk: 0x09));
        Assert.Equal(("7", TypingKeyRole.Text), Fake(text, 0x47, vk: 0x67));
        Assert.Equal(("/", TypingKeyRole.Text), Fake(text, 0xE035, vk: 0x6F));
        Assert.Equal(TypingKeyRole.Other, Fake(text, 0x3B, vk: 0x70).Role); // F1
    }

    [Fact]
    public void Sanitized_drops_control_characters_except_tab_lf_cr_and_caps_at_8_units()
    {
        Assert.Equal("a\tb\r\n", KeyText.Sanitized("a\u0001\tb\u007F\r\n"));
        Assert.Equal("abcdefgh", KeyText.Sanitized("abcdefghij"));
    }

    // --- Step 1: the hook side ---------------------------------------------------------------------------------

    [Fact]
    public void Ten_thousand_keys_take_under_a_millisecond_each_and_allocate_nothing()
    {
        var source = Source();
        var ring = source.Ring;
        for (var i = 0; i < 2000; i++)
        {
            source.OnKey(Letter('a'), false);
            source.OnKey(Letter('a', down: false), false);
            ring.TryRead(out _);
        }

        // One key may be preempted or meet a GC pause on a busy machine (CI), so the bound is on the 99.9th
        // percentile, not the single slowest key. The array exists before the allocation count starts.
        var ticks = new long[10_000];
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++)
        {
            var e = (i & 1) == 0 ? Letter('g') : Letter('g', down: false);
            var start = Stopwatch.GetTimestamp();
            source.OnKey(e, false);
            ticks[i] = Stopwatch.GetTimestamp() - start;
            ring.TryRead(out _);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Array.Sort(ticks);
        var p999Ms = ticks[9_989] * 1000.0 / Stopwatch.Frequency;
        var maxMs = ticks[^1] * 1000.0 / Stopwatch.Frequency;
        TestContext.Current.SendDiagnosticMessage($"OnKey p99.9 {p999Ms:0.000} ms, max {maxMs:0.000} ms, allocated {allocated} bytes over 10,000 keys");
        Assert.True(p999Ms < 1, $"p99.9 {p999Ms} ms");
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Key_downs_go_to_the_ring_with_scan_code_and_modifiers_and_ups_and_modifiers_do_not()
    {
        var source = Source();
        source.OnKey(Raw(VirtualKeys.LeftShift, 0x2A, true), false);
        source.OnKey(Letter('g'), false);
        source.OnKey(Letter('g', down: false), false);
        source.OnKey(Raw(VirtualKeys.LeftShift, 0x2A, false), false);
        source.OnKey(Raw(0x0D, 0x1C, true, extended: true), false);

        Assert.True(source.Ring.TryRead(out var g));
        Assert.Equal((ushort)0x22, g.ScanCode);
        Assert.True(g.Modifiers.HasFlag(HookModifiers.Shift));
        Assert.True(source.Ring.TryRead(out var enter));
        Assert.Equal((ushort)0xE01C, enter.ScanCode);
        Assert.False(enter.Modifiers.HasFlag(HookModifiers.Shift));
        Assert.False(source.Ring.TryRead(out _));
    }

    [Fact]
    public void AltGr_synthetic_ctrl_is_not_ctrl_and_Diduny_own_input_is_ignored()
    {
        var source = Source();
        source.OnKey(Raw(VirtualKeys.LeftControl, ScanCodes.AltGrSyntheticControl, true), false);
        source.OnKey(Raw(VirtualKeys.RightMenu, 0x38, true, extended: true), false);
        source.OnKey(Letter('e'), false);
        source.OnKey(Letter('a') with { IsInjected = true, ExtraInfo = SyntheticMarker.Extra }, false);

        Assert.True(source.Ring.TryRead(out var e));
        Assert.Equal(HookModifiers.AltGr, e.Modifiers & ~HookModifiers.CapsLock);
        Assert.False(source.Ring.TryRead(out _));
    }

    [Fact]
    public void Disabled_source_forwards_nothing()
    {
        var source = Source();
        source.Enabled = false;
        Assert.False(source.OnKey(Letter('g'), false));
        Assert.Equal(0, source.Ring.Count);
    }

    [Fact]
    public void Full_ring_drops_and_counts()
    {
        var source = new TypingKeySource(new TypingInputRing(4)) { Enabled = true };
        for (var i = 0; i < 6; i++)
        {
            source.OnKey(Letter('g'), false);
        }

        Assert.Equal(4, source.Ring.Count);
        Assert.Equal(2, source.Dropped);
    }

    // --- Proposal gate (spec 13 section 6.3) -------------------------------------------------------------------

    [Fact]
    public void Armed_proposal_gate_swallows_Enter_numpad_Enter_and_Esc_with_their_ups_and_posts_them()
    {
        var source = Source();
        TypingProposalKeyGate.Arm();
        try
        {
            Assert.True(source.OnKey(Raw(0x0D, 0x1C, true), false));
            Assert.True(source.OnKey(Raw(0x0D, 0x1C, false), false));
            Assert.True(source.OnKey(Raw(0x0D, 0x1C, true, extended: true), false));
            Assert.True(source.OnKey(Raw(0x0D, 0x1C, false, extended: true), false));
            Assert.True(source.OnKey(Raw(0x1B, 0x01, true), false));
            Assert.True(source.OnKey(Raw(0x1B, 0x01, false), false));
            Assert.False(source.OnKey(Letter('g'), false));

            source.OnKey(Raw(VirtualKeys.LeftControl, 0x1D, true), false);
            Assert.False(source.OnKey(Raw(0x0D, 0x1C, true), false));
            Assert.False(source.OnKey(Raw(0x0D, 0x1C, false), false));
            source.OnKey(Raw(VirtualKeys.LeftControl, 0x1D, false), false);
        }
        finally
        {
            TypingProposalKeyGate.Disarm();
        }

        Assert.False(source.OnKey(Raw(0x0D, 0x1C, true), false));

        var kinds = new List<(TypingInputKind, ushort)>();
        while (source.Ring.TryRead(out var e))
        {
            kinds.Add((e.Kind, e.VirtualKey));
        }

        Assert.Equal(
            [
                (TypingInputKind.ProposalKey, (ushort)TypingProposalKey.Accept),
                (TypingInputKind.ProposalKey, (ushort)TypingProposalKey.Accept),
                (TypingInputKind.ProposalKey, (ushort)TypingProposalKey.Dismiss),
                (TypingInputKind.KeyDown, (ushort)'G'),
                (TypingInputKind.KeyDown, (ushort)0x0D),
                (TypingInputKind.KeyDown, (ushort)0x0D),
            ],
            kinds);
    }

    // --- In-flight gate (spec 13 section 6.7, Q77) -------------------------------------------------------------

    [Fact]
    public void In_flight_gate_holds_user_keys_and_resends_them_by_scan_code_in_order()
    {
        var sent = new List<INPUT[]>();
        var source = Source(sent);
        source.ArmInFlightGate();
        Assert.True(source.OnKey(Letter('c'), false));
        Assert.True(source.OnKey(Letter('c', down: false), false));
        Assert.True(source.OnKey(Letter('d'), false));
        Assert.True(source.OnKey(Letter('d', down: false), false));
        Assert.Equal(0, source.Ring.Count);

        source.ReleaseHeldKeys();
        Assert.False(source.IsHolding);
        var inputs = Assert.Single(sent);
        Assert.Equal([0x2E, 0x2E, 0x20, 0x20], inputs.Select(i => (int)i.Anonymous.ki.wScan));
        Assert.All(inputs, i => Assert.True(i.Anonymous.ki.dwFlags.HasFlag(KEYBD_EVENT_FLAGS.KEYEVENTF_SCANCODE)));
        Assert.All(inputs, i => Assert.Equal(SyntheticMarker.Extra, i.Anonymous.ki.dwExtraInfo));

        // The re-sent keys come back with Diduny's marker; they are the user's text again, in order.
        Assert.False(source.OnKey(Letter('c') with { IsInjected = true, ExtraInfo = SyntheticMarker.Extra }, false));
        Assert.False(source.OnKey(Letter('c', down: false) with { IsInjected = true, ExtraInfo = SyntheticMarker.Extra }, false));
        // A Diduny event that is not the next re-sent key (a paste) stays ignored.
        Assert.False(source.OnKey(Letter('a') with { IsInjected = true, ExtraInfo = SyntheticMarker.Extra }, false));
        Assert.False(source.OnKey(Letter('d') with { IsInjected = true, ExtraInfo = SyntheticMarker.Extra }, false));
        Assert.True(source.Ring.TryRead(out var c));
        Assert.Equal((ushort)0x2E, c.ScanCode);
        Assert.True(source.Ring.TryRead(out var d));
        Assert.Equal((ushort)0x20, d.ScanCode);
        Assert.False(source.Ring.TryRead(out _));
    }

    [Fact]
    public void A_boundary_passes_and_closes_the_gate_until_the_worker_judged_it()
    {
        var sent = new List<INPUT[]>();
        var source = Source(sent);
        Assert.False(source.OnKey(Letter(' '), false));
        Assert.True(source.IsHolding);
        Assert.True(source.OnKey(Letter('c'), false));
        Assert.True(source.Ring.TryRead(out var space));
        Assert.Equal((ushort)0x39, space.ScanCode);
        Assert.False(source.Ring.TryRead(out _));

        source.ReleaseHeldKeys();
        Assert.Single(sent);

        // Ctrl+Space is a chord, not a boundary; with the option off nothing is held.
        source.OnKey(Raw(VirtualKeys.LeftControl, 0x1D, true), false);
        source.OnKey(Letter(' '), false);
        Assert.False(source.IsHolding);
        source.OnKey(Raw(VirtualKeys.LeftControl, 0x1D, false), false);
        source.HoldAfterBoundary = false;
        source.OnKey(Letter(' '), false);
        Assert.False(source.IsHolding);
    }

    [Fact]
    public void The_worker_releases_the_keys_held_after_a_boundary()
    {
        var sent = new List<INPUT[]>();
        var source = Source(sent);
        var sink = new RecordingSink { Expect = new CountdownEvent(1) };
        using var worker = new TypingWorker(source, new FakeProbe(), new KeyText(_ => FakeMap));
        source.OnKey(Letter(' '), false);
        Assert.True(source.OnKey(Letter('c'), false));
        worker.Start(sink);
        Assert.True(sink.Expect.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        worker.Send(() => { });
        Assert.False(source.IsHolding);
        Assert.Single(sent);
    }

    [Fact]
    public void Keys_the_gesture_engine_swallowed_are_not_held()
    {
        var sent = new List<INPUT[]>();
        var source = Source(sent);
        source.ArmInFlightGate();
        Assert.True(source.OnKey(Raw(VirtualKeys.RightMenu, 0x38, true, extended: true), swallowed: true));
        source.ReleaseHeldKeys();
        Assert.Empty(sent);
    }

    [Fact]
    public void In_flight_gate_flushes_by_itself_at_64_events()
    {
        var sent = new List<INPUT[]>();
        var source = Source(sent);
        source.ArmInFlightGate();
        for (var i = 0; i < TypingKeySource.HoldCap; i++)
        {
            Assert.True(source.OnKey(Letter('g', down: (i & 1) == 0), false));
        }

        Assert.False(source.IsHolding);
        Assert.Equal(TypingKeySource.HoldCap, Assert.Single(sent).Length);
        Assert.False(source.OnKey(Letter('h'), false));
    }

    [Fact]
    public void In_flight_gate_flushes_by_itself_after_300_ms()
    {
        var sent = new List<INPUT[]>();
        var source = Source(sent);
        source.ArmInFlightGate();
        Assert.True(source.OnKey(Letter('g'), false));
        Thread.Sleep(TimeSpan.FromSeconds(TypingKeySource.HoldCapSeconds + 0.05));
        Assert.True(source.OnKey(Letter('g', down: false), false));
        Assert.False(source.IsHolding);
        Assert.Equal(2, Assert.Single(sent).Length);
    }

    // --- TextWriter (spec 13 section 6.7) ----------------------------------------------------------------------

    private sealed class FakeField(Func<string?> text) : IFocusedField
    {
        public int Reads { get; private set; }

        public FieldSnapshot? Snapshot() => null;

        public bool IsPassword() => false;

        public string? TextBeforeCaret(int maxLength)
        {
            Reads++;
            return text();
        }

        public CaretRect? Caret() => null;
    }

    [Fact]
    public void Write_events_are_backspaces_then_unicode_units_with_return_and_tab_by_key()
    {
        var inputs = Diduny.Win.Native.Input.Typing.TextWriter.Inputs(2, "a😀\r\n\t");
        var keys = inputs.Select(i => (i.Anonymous.ki.wVk, i.Anonymous.ki.wScan, i.Anonymous.ki.dwFlags)).ToList();
        Assert.Equal(14, keys.Count);
        Assert.Equal((VIRTUAL_KEY)0x08, keys[0].wVk);
        Assert.Equal(KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP, keys[3].dwFlags);
        Assert.Equal('a', (char)keys[4].wScan);
        Assert.Equal(KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE, keys[4].dwFlags);
        Assert.Equal('\uD83D', (char)keys[6].wScan);
        Assert.Equal('\uDE00', (char)keys[8].wScan);
        Assert.Equal((VIRTUAL_KEY)VirtualKeys.Return, keys[10].wVk);
        Assert.Equal((VIRTUAL_KEY)0x09, keys[12].wVk);
        Assert.All(inputs, i => Assert.Equal(SyntheticMarker.Extra, i.Anonymous.ki.dwExtraInfo));
    }

    [Fact]
    public void Write_outcomes_committed_sent_not_confirmed_and_failed()
    {
        var field = new FakeField(() => "ok привіт ");
        var source = Source();
        var writer = new Diduny.Win.Native.Input.Typing.TextWriter(source, field, inputs => (uint)inputs.Length);

        Assert.Equal(TextWriteOutcome.Committed, writer.Write(new TextWrite(7, "привіт ", "привіт ")));
        Assert.True(source.IsHolding);
        writer.ReleaseHeldKeys();
        Assert.Equal(TextWriteOutcome.Sent, writer.Write(new TextWrite(7, "привіт ", null)));
        writer.ReleaseHeldKeys();

        var stale = new FakeField(() => "ghbdsn ");
        var notConfirmed = new Diduny.Win.Native.Input.Typing.TextWriter(source, stale, inputs => (uint)inputs.Length);
        Assert.Equal(TextWriteOutcome.NotConfirmed, notConfirmed.Write(new TextWrite(7, "привіт ", "привіт ")));
        Assert.Equal(Diduny.Win.Native.Input.Typing.TextWriter.ReadbackAttempts, stale.Reads);
        notConfirmed.ReleaseHeldKeys();

        var uipi = new Diduny.Win.Native.Input.Typing.TextWriter(source, field, inputs => 0);
        Assert.Equal(TextWriteOutcome.Failed, uipi.Write(new TextWrite(7, "привіт ", "привіт ")));
        uipi.ReleaseHeldKeys();
    }

    [Fact]
    public void Write_with_unread_input_in_the_ring_sends_nothing()
    {
        var source = Source();
        source.OnKey(Letter('c'), false);
        var calls = 0;
        var writer = new Diduny.Win.Native.Input.Typing.TextWriter(source, new FakeField(() => "ghbdsn "), inputs => { calls++; return (uint)inputs.Length; });
        Assert.Equal(TextWriteOutcome.Failed, writer.Write(new TextWrite(7, "привіт ", "привіт ")));
        Assert.Equal(0, calls);
        writer.ReleaseHeldKeys();
    }

    [Fact]
    public void Readback_compares_line_ends_loosely()
    {
        var writer = new Diduny.Win.Native.Input.Typing.TextWriter(Source(), new FakeField(() => "x\rпривіт\r"), inputs => (uint)inputs.Length);
        Assert.Equal(TextWriteOutcome.Committed, writer.Write(new TextWrite(7, "привіт\r\n", "привіт\r\n")));
    }

    // --- Layouts (spec 13 section 5.5) -------------------------------------------------------------------------

    [Fact]
    public void Switch_requests_checks_after_150_ms_and_retries_once()
    {
        var current = "A";
        var requests = 0;
        var waits = new List<TimeSpan>();
        var layouts = new WindowsLayouts(() => ["A", "B", "C"], () => ["C"], id => { requests++; if (requests == 2) { current = id; } return true; }, () => current, waits.Add);

        Assert.Equal(["B"], layouts.CandidateTargets("A"));
        Assert.True(layouts.SwitchTo("B"));
        Assert.Equal(2, requests);
        Assert.Equal([WindowsLayouts.SwitchCheckDelay, WindowsLayouts.SwitchCheckDelay], waits);

        requests = 10;
        Assert.False(layouts.SwitchTo("C"));
        Assert.Equal(12, requests);
    }

    [Fact]
    public void Language_tag_comes_from_the_HKL_language_id()
    {
        Assert.Equal("uk", WindowsLayouts.LanguageTag("FFFFFFFFF0A80422"));
        Assert.Equal("en", WindowsLayouts.LanguageTag("0000000004090409"));
    }

    // --- App policy, IME, elevation (spec 13 sections 6.8, 6.9, 9) ---------------------------------------------

    [Theory]
    [InlineData("mstsc.exe", WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.RemoteConsole)]
    [InlineData("VMConnect.exe", WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.RemoteConsole)]
    [InlineData("keepassxc.exe", WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.PasswordManager)]
    [InlineData("1password.exe", WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.PasswordManager)]
    [InlineData("windowsterminal.exe", WindowsBuiltInPolicy.SuggestOnly, WindowsPolicyReason.Terminal)]
    [InlineData("conhost.exe", WindowsBuiltInPolicy.SuggestOnly, WindowsPolicyReason.Terminal)]
    [InlineData("notepad.exe", WindowsBuiltInPolicy.None, WindowsPolicyReason.None)]
    [InlineData(null, WindowsBuiltInPolicy.None, WindowsPolicyReason.None)]
    public void Built_in_app_policy_table(string? image, WindowsBuiltInPolicy policy, WindowsPolicyReason reason) =>
        Assert.Equal(new WindowsAppRule(policy, reason), WindowsAppPolicy.For(image, elevated: false, isSelf: false));

    [Fact]
    public void Elevated_windows_and_Diduny_itself_are_disabled_whatever_the_name()
    {
        Assert.Equal(new WindowsAppRule(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.Elevated), WindowsAppPolicy.For("notepad.exe", elevated: true, isSelf: false));
        Assert.Equal(new WindowsAppRule(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.Self), WindowsAppPolicy.For("diduny.exe", elevated: false, isSelf: true));
        Assert.Equal(12, WindowsAppPolicy.KnownImages.Count);
    }

    [Fact]
    public void IME_layouts_and_languages()
    {
        Assert.True(ImeState.IsImeLayout(unchecked((nint)0xE0010411)));
        Assert.False(ImeState.IsImeLayout(0x04110411));
        Assert.True(ImeState.IsImeLanguage(0x04110411));
        Assert.True(ImeState.IsImeLanguage(0x08040804));
        Assert.False(ImeState.IsImeLanguage(0x04090409));
        Assert.False(ImeState.IsImeLanguage(unchecked((nint)0xF0A80422)));
    }

    [Fact]
    public void This_process_is_not_above_itself_and_a_missing_process_counts_as_above()
    {
        var check = new ElevationCheck();
        Assert.False(check.IsAboveUs((uint)Environment.ProcessId));
        Assert.True(check.IsAboveUs(0xFFFFFFF0));
    }

    // --- The worker (spec 13 section 2.1) ----------------------------------------------------------------------

    private sealed class FakeProbe : ITypingContextProbe
    {
        public Dictionary<nint, (uint, string?, bool)> Windows { get; } = [];

        public bool Ime { get; set; }

        public (uint ProcessId, string? ImageName, bool Elevated) Describe(nint window) =>
            Windows.TryGetValue(window, out var d) ? d : (1, "notepad.exe", false);

        public bool ImeActive(nint layout, nint window) => Ime;
    }

    private sealed class RecordingSink : ITypingInputSink
    {
        public List<string> Events { get; } = [];

        public CountdownEvent? Expect { get; set; }

        public void OnKeyDown(TypedKey key) => Add($"key {key.Text} {key.Role} {key.ImageName} {key.AppRule.Policy}");

        public void OnMouseDown(int x, int y) => Add($"mouse {x},{y}");

        public void OnProposalKey(TypingProposalKey key) => Add($"proposal {key}");

        public void OnContextChanged(TypingContextChange change) => Add($"context {change}");

        private void Add(string text)
        {
            lock (Events)
            {
                Events.Add(text);
            }

            Expect?.Signal();
        }
    }

    private static void Push(TypingKeySource source, TypingKeyEvent e)
    {
        Assert.True(source.Ring.TryWrite(e));
        source.Wake?.Set();
    }

    private static List<string> RunWorker(FakeProbe probe, int expectedEvents, params TypingKeyEvent[] events)
    {
        var source = new TypingKeySource(new TypingInputRing());
        var sink = new RecordingSink { Expect = new CountdownEvent(expectedEvents) };
        using var worker = new TypingWorker(source, probe, new KeyText(_ => FakeMap));
        worker.Start(sink);
        foreach (var e in events)
        {
            Push(source, e);
        }

        Assert.True(sink.Expect.Wait(TimeSpan.FromSeconds(5)));
        worker.Send(() => { });
        lock (sink.Events)
        {
            return [.. sink.Events];
        }
    }

    private static TypingKeyEvent KeyIn(nint window, ushort scan) => new(TypingInputKind.KeyDown, scan, 0, 0, 1, window, 0);

    [Fact]
    public void Worker_turns_keys_into_text_and_tells_the_sink_about_windows_policy_and_mouse()
    {
        var probe = new FakeProbe();
        probe.Windows[2] = (2, "keepass.exe", false);
        probe.Windows[3] = (3, "windowsterminal.exe", false);
        probe.Windows[4] = (4, "notepad.exe", true);
        string[] expected =
        [
            "key q Text notepad.exe None",
            "key   Boundary notepad.exe None",
            "context ForegroundChanged",
            "context Idle",
            "context ForegroundChanged",
            "key e Text windowsterminal.exe SuggestOnly",
            "context ForegroundChanged",
            "context Idle",
            "context ForegroundChanged",
            "key q Text notepad.exe None",
            "mouse 5,6",
            "proposal Dismiss",
        ];

        var events = RunWorker(
            probe,
            expected.Length,
            KeyIn(1, 0x10),
            KeyIn(1, 0x39),
            KeyIn(2, 0x10), // password manager: idle
            KeyIn(2, 0x10), // still idle: nothing
            KeyIn(3, 0x12), // terminal: suggest only
            KeyIn(4, 0x10), // elevated: idle
            KeyIn(1, 0x10),
            new TypingKeyEvent(TypingInputKind.MouseDown, 0, 0, 0, 0, 0, 0, 5, 6),
            new TypingKeyEvent(TypingInputKind.ProposalKey, 0x01, (ushort)TypingProposalKey.Dismiss, 0, 0, 0, 0));

        Assert.Equal(expected, events);
    }

    [Fact]
    public void Worker_stays_idle_while_an_IME_types()
    {
        var events = RunWorker(new FakeProbe { Ime = true }, 1, KeyIn(1, 0x10), KeyIn(1, 0x12));
        Assert.Equal(["context Idle"], events);
    }

    [Fact]
    public void Worker_timers_run_on_the_worker_and_cancelled_ones_do_not()
    {
        var source = new TypingKeySource(new TypingInputRing());
        using var worker = new TypingWorker(source, new FakeProbe(), new KeyText(_ => FakeMap));
        worker.Start(new RecordingSink());
        using var ran = new ManualResetEventSlim();
        var onWorker = false;
        var cancelled = worker.Schedule(0.02, () => throw new InvalidOperationException("cancelled timer ran"));
        cancelled.Cancel();
        worker.Schedule(0.05, () =>
        {
            onWorker = worker.IsOnWorker && SynchronizationContext.Current is not null;
            ran.Set();
        });
        Assert.True(ran.Wait(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.True(onWorker);
    }

    [Fact]
    public void Histogram_buckets_max_and_p99()
    {
        var histogram = new HookLatencyHistogram();
        var ms = Stopwatch.Frequency / 1000.0;
        for (var i = 0; i < 99; i++)
        {
            histogram.Record((long)(0.05 * ms));
        }

        histogram.Record((long)(3 * ms));
        var snapshot = histogram.Snapshot();
        Assert.Equal(100, snapshot.Total);
        Assert.Equal(99, snapshot.Counts[0]);
        Assert.Equal(1, snapshot.Counts[4]);
        Assert.Equal(0.1, snapshot.QuantileUpperBoundMs(0.99));
        Assert.Equal(5, snapshot.QuantileUpperBoundMs(1));
        Assert.InRange(snapshot.MaxMs, 2.9, 3.1);
        Assert.StartsWith("n=100 ", snapshot.Describe(), StringComparison.Ordinal);
    }
}
