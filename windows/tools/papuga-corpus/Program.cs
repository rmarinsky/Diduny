using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Input.Typing;

namespace Diduny.Win.Tools.PapugaCorpus;

/// <summary>
/// P8 S3 system harness (spec 13 sections 16 and 18.4). Modes:
///   latency [n]    n key events (unassigned VK 0x88) into the harness window; prints hook_ms (check 16, short form)
///   field          password, signature and readback of the harness edits (check 10, Win32 ES_PASSWORD part)
///   edit [ids]     the continuation cases (or the given ids) typed into the harness edit, stub controller
///   notepad [ids]  the same into a Notepad window the harness opens with a scratch file, then closes
///   corpus [ids]   all 280 cases (or the given ids) typed into the harness edit, the real S2 controller
///   notepad-real [ids]  the given cases into a Notepad window the harness opens, the real S2 controller
///   hookonly ...   diagnostics: is the keyboard hook called (with the in-process WinForms window it is not)
/// Safety: keys are sent one by one, each only while the harness's own target window is in front; otherwise the run
/// stops. The stub and the real controller see only the keys of that window. Nothing typed is logged; the report holds
/// case ids and results.
/// </summary>
internal static class Program
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static readonly string CorpusPath = FindCorpus();

    [STAThread]
    private static int Main(string[] args)
    {
        Diduny.Win.Core.Logging.Log.AddSink(new ConsoleSink());
        var mode = args.Length > 0 ? args[0] : "edit";
        var rest = args.Skip(1).ToArray();
        try
        {
            return mode switch
            {
                "latency" => Latency(rest.Length > 0 ? int.Parse(rest[0], CultureInfo.InvariantCulture) : 10_000),
                "field" => Field(),
                "edit" => Cases(Target.Edit, rest),
                "notepad" => Cases(Target.Notepad, rest),
                "corpus" => Cases(Target.Edit, rest, real: true),
                "notepad-real" => Cases(Target.Notepad, rest, real: true),
                "window" => ServeWindow(),
                "hookonly" => HookOnly(rest),
                _ => Usage(),
            };
        }
        catch (AbortException ex)
        {
            Console.WriteLine($"ABORTED: {ex.Message}");
            return 3;
        }
    }

    private static string FindCorpus()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "shared", "papuga", "corpus.json");
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new AbortException("shared/papuga/corpus.json not found above the harness");
    }

    private static int Usage()
    {
        Console.WriteLine("usage: PapugaCorpus latency [n] | field | edit [ids] | notepad [ids] | corpus [ids] | notepad-real [ids] | hookonly [ui] [host] [front]");
        return 2;
    }

    /// <summary>Child process of <see cref="ChildEditWindow"/>: shows the edit, prints its handle, lives until stdin closes.</summary>
    private static int ServeWindow()
    {
        using var ui = HarnessUi.Start();
        Console.WriteLine(ui.FormHandle.ToString(CultureInfo.InvariantCulture));
        Console.Out.Flush();
        Console.In.ReadToEnd();
        return 0;
    }

    private static int HookOnly(string[] parts)
    {
        using var ui = parts.Contains("ui") ? HarnessUi.Start() : null;
        using var hook = new KeyboardHook(_ => { }, output => new KeyboardGestureEngine((Diduny.Win.Core.Time.IDelayScheduler)output, new ShortcutCaptureSession(), output));
        hook.Start();
        using var host = parts.Contains("host") ? new TypingInputHost(hook) : null;
        if (host is not null)
        {
            host.Start(new StubSink(host, () => 0, StubMode.Echo, null, null));
        }

        if (parts.Contains("front"))
        {
            ui?.BringToFront();
        }

        Thread.Sleep(300);
        Injector.SendVirtualKeys(0x88, 10);
        Thread.Sleep(500);
        Console.WriteLine($"hook only: {hook.HookLatency.Snapshot().Describe()}");
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------

    private static int Latency(int count)
    {
        using var window = ChildEditWindow.Open();
        using var pipeline = new Pipeline(() => window.Handle, StubMode.Echo);
        window.BringToFront();
        var sent = 0;
        while (sent < count)
        {
            Injector.RequireForeground(window.Handle);
            var batch = Math.Min(50, count - sent);
            Injector.SendVirtualKeys(0x88, batch);
            sent += batch;
            Thread.Sleep(5);
        }

        Thread.Sleep(300);
        var snapshot = pipeline.Hook.HookLatency.Snapshot();
        Console.WriteLine($"latency: injected {count} key-downs + {count} key-ups; worker saw {pipeline.Sink.KeysSeen} key-downs");
        Console.WriteLine($"hook_ms {snapshot.Describe()}");
        var p99 = snapshot.QuantileUpperBoundMs(0.99);
        var ok = snapshot.MaxMs < 10 && p99 <= 1;
        Console.WriteLine(ok ? "PASS max < 10 ms, p99 <= 1 ms" : "FAIL");
        return ok ? 0 : 1;
    }

    private static int Field()
    {
        using var ui = HarnessUi.Start();
        using var pipeline = new Pipeline(() => ui.FormHandle, StubMode.Echo);
        ui.BringToFront();
        var ok = true;

        ui.Run(() =>
        {
            ui.Edit.Text = "one two";
            ui.Edit.Focus();
            ui.Edit.SelectionStart = ui.Edit.Text.Length;
        });
        Thread.Sleep(200);
        Injector.RequireForeground(ui.FormHandle);
        var plain = pipeline.OnWorker(() => (pipeline.Host.Field.Snapshot(), pipeline.Host.Field.IsPassword(), pipeline.Host.Field.TextBeforeCaret(4)));
        Console.WriteLine($"edit: password={plain.Item1?.IsPassword} readable={plain.Item1?.IsReadable} isPassword={plain.Item2} controlType={plain.Item1?.Signature.ControlType} readback-ok={plain.Item3 == " two"}");
        ok &= plain.Item1 is { IsPassword: false, IsReadable: true } && !plain.Item2 && plain.Item3 == " two";

        ui.Run(() => ui.Edit.SelectionStart = 3);
        Thread.Sleep(100);
        var middle = pipeline.OnWorker(() => pipeline.Host.Field.TextBeforeCaret(3));
        Console.WriteLine($"edit caret in the middle: readback-ok={middle == "one"}");
        ok &= middle == "one";

        ui.Run(() =>
        {
            ui.Password.Text = "secret";
            ui.Password.Focus();
        });
        Thread.Sleep(200);
        var secret = pipeline.OnWorker(() => (pipeline.Host.Field.Snapshot(), pipeline.Host.Field.IsPassword(), pipeline.Host.Field.TextBeforeCaret(6)));
        Console.WriteLine($"password edit: password={secret.Item1?.IsPassword} readable={secret.Item1?.IsReadable} private={secret.Item1?.IsPrivate} isPassword={secret.Item2} readback-null={secret.Item3 is null}");
        ok &= secret.Item1 is { IsPassword: true, IsPrivate: true } && secret.Item2 && secret.Item3 is null;

        var signatureStable = pipeline.OnWorker(() => pipeline.Host.Field.Snapshot()?.Signature == pipeline.Host.Field.Snapshot()?.Signature);
        Console.WriteLine($"signature stable: {signatureStable}");
        ok &= signatureStable;

        var caret = pipeline.OnWorker(() => pipeline.Host.Field.Caret());
        Console.WriteLine($"caret known: {caret is not null}");
        Console.WriteLine(ok ? "PASS" : "FAIL");
        return ok ? 0 : 1;
    }

    // ---------------------------------------------------------------------------------------------------------

    private enum Target
    {
        Edit,
        Notepad,
    }

    private static int Cases(Target target, string[] ids, bool real = false)
    {
        var all = LoadCases();
        var cases = ids.Length > 0
            ? [.. all.Where(c => ids.Contains(c.Id, StringComparer.Ordinal))]
            : real ? all : all.Where(c => c.Layer == "continuation").ToList();
        var layouts = KeyboardLayouts.Ordered();
        var source = layouts.FirstOrDefault(id => id.EndsWith("0409", StringComparison.Ordinal))
            ?? throw new AbortException("en-US layout is not installed");
        var uk = layouts.FirstOrDefault(id => id.EndsWith("0422", StringComparison.Ordinal))
            ?? throw new AbortException("a Ukrainian layout is not installed");

        // The edit lives in a child process: a WinForms message loop in the hook's own process stops the low-level
        // keyboard hook from being called (seen on this machine; the app has no WinForms).
        using ITargetWindow targetWindow = target == Target.Edit ? ChildEditWindow.Open() : NotepadWindow.Open();
        var window = targetWindow.Handle;
        using var pipeline = real ? Pipeline.WithController(() => window) : new Pipeline(() => window, StubMode.Convert, source, uk);
        targetWindow.BringToFront();

        var passed = 0;
        var report = new List<object>();
        try
        {
            foreach (var c in cases)
            {
                Injector.RequireForeground(window);
                Clear(window);
                SetLayout(window, source);
                pipeline.Sink.Reset();

                foreach (var (scan, shift) in Strokes(c.WinStrokes))
                {
                    Injector.RequireForeground(window);
                    Injector.SendScanCode(scan, shift);
                    Thread.Sleep(Injector.KeyDelay);
                }

                Thread.Sleep(c.ObservationDelayMS + 400);
                var text = ReadText(pipeline);
                var layout = KeyboardLayouts.Current();
                var textOk = string.Equals(text, c.WinExpectedText, StringComparison.Ordinal);
                var layoutOk = layout.EndsWith(c.WinExpectedLayout[^4..], StringComparison.OrdinalIgnoreCase);
                var ok = textOk && layoutOk;
                passed += ok ? 1 : 0;
                Console.WriteLine($"{c.Id}: {(ok ? "PASS" : "FAIL")} text={(textOk ? "ok" : "differs")} layout={(layoutOk ? "ok" : "differs")} writes={pipeline.Sink.Outcomes} len={text.Length} held={pipeline.Host.Source.HeldTotal} keys={pipeline.Sink.KeysSeen} diag={pipeline.Sink.Diagnostics}");
                report.Add(new { id = c.Id, pass = ok, textOk, layoutOk, writes = pipeline.Sink.Outcomes });
            }
        }
        finally
        {
            if (Injector.Foreground() == window)
            {
                Clear(window);
            }

            targetWindow.Close();
        }

        var controller = real ? "real controller" : "stub controller";
        Console.WriteLine($"{passed} of {cases.Count} cases passed ({target}, {controller}, key gap {Injector.KeyDelay.TotalMilliseconds} ms)");
        File.WriteAllText(
            Path.Combine(AppContext.BaseDirectory, $"papuga-harness-{target.ToString().ToLowerInvariant()}{(real ? "-real" : string.Empty)}.json"),
            JsonSerializer.Serialize(new { target = target.ToString(), passed, total = cases.Count, cases = report }, Indented));
        return passed == cases.Count ? 0 : 1;
    }

    private static void Clear(nint window)
    {
        Injector.RequireForeground(window);
        Injector.SendCtrl(0x1E); // Ctrl+A
        Thread.Sleep(50);
        Injector.RequireForeground(window);
        Injector.SendScanCode(0x0E, false); // Backspace
        Thread.Sleep(100);
    }

    private static string ReadText(Pipeline pipeline)
    {
        return pipeline.OnWorker(() => pipeline.Host.Field.TextBeforeCaret(200)) ?? "<no readback>";
    }

    private static void SetLayout(nint window, string id)
    {
        for (var i = 0; i < 3 && !string.Equals(KeyboardLayouts.Current(), id, StringComparison.Ordinal); i++)
        {
            Injector.RequireForeground(window);
            KeyboardLayouts.Request(id);
            Thread.Sleep(150);
        }

        if (!string.Equals(KeyboardLayouts.Current(), id, StringComparison.Ordinal))
        {
            throw new AbortException("could not set the source layout");
        }
    }

    private static IEnumerable<(ushort Scan, bool Shift)> Strokes(string strokes) =>
        strokes.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.StartsWith('+')
                ? (ushort.Parse(t[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture), true)
                : (ushort.Parse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture), false));

    private static List<CorpusCase> LoadCases()
    {
        using var stream = File.OpenRead(CorpusPath);
        using var document = JsonDocument.Parse(stream);
        return [.. document.RootElement.GetProperty("cases").EnumerateArray().Select(c => new CorpusCase(
            c.GetProperty("id").GetString()!,
            c.GetProperty("layer").GetString()!,
            c.GetProperty("expect").GetString()!,
            c.GetProperty("winStrokes").GetString()!,
            c.GetProperty("winExpectedText").GetString()!,
            c.GetProperty("winExpectedLayout").GetString()!,
            c.GetProperty("observationDelayMS").GetInt32()))];
    }
}

/// <summary>Diduny's log (already privacy-filtered) on the console: input category and warnings.</summary>
internal sealed class ConsoleSink : Diduny.Win.Core.Logging.ILogSink
{
    public void Write(DateTimeOffset time, string category, Diduny.Win.Core.Logging.LogLevel level, string message)
    {
        if (level >= Diduny.Win.Core.Logging.LogLevel.Warning || category == "input")
        {
            Console.WriteLine($"  log {category} {level}: {message}");
        }
    }
}

internal sealed record CorpusCase(string Id, string Layer, string Expect, string WinStrokes, string WinExpectedText, string WinExpectedLayout, int ObservationDelayMS);

internal sealed class AbortException(string message) : Exception(message);

internal enum StubMode
{
    /// <summary>Rewrite every word as itself (spec 13 section 18.4: "a stub controller that echoes words").</summary>
    Echo,

    /// <summary>Rewrite every word typed on the source layout as the same keys on the target layout, then switch. A
    /// stand-in for the real evaluator: it exercises the writer, the in-flight queue and the switch, not the decision.</summary>
    Convert,
}

/// <summary>What the case runner reads from a controller: counts only.</summary>
internal interface IHarnessSink : ITypingInputSink
{
    int KeysSeen { get; }

    string Outcomes { get; }

    string Diagnostics { get; }

    void Reset();
}

/// <summary>The real hook, source, worker, field, writer and layouts with the stub or the real controller.</summary>
internal sealed class Pipeline : IDisposable
{
    private readonly string? storage;
    private TypingEngine? engine;

    public Pipeline(Func<nint> target, StubMode mode, string? source = null, string? targetLayout = null)
    {
        Hook = NewHook();
        Host = new TypingInputHost(Hook);
        Sink = new StubSink(Host, target, mode, source, targetLayout);
        Host.Start(Sink);
    }

    private Pipeline(Func<nint> target)
    {
        // The data loads before the first key, as in the app (spec 13 section 2.1).
        Diduny.Win.Core.Typing.Papuga.NGramScorer.Prepare();
        Diduny.Win.Core.Typing.Papuga.Spelling.HunspellSpellChecker.Shared.Prepare();
        var checker = Diduny.Win.Core.Typing.Papuga.Spelling.HybridSpellChecker.Production();
        checker.IndexLoad.GetAwaiter().GetResult();

        Hook = NewHook();
        Host = new TypingInputHost(Hook);
        storage = Path.Combine(Path.GetTempPath(), "papuga-harness-" + Guid.NewGuid().ToString("N"));
        var adapter = new TypingControllerSink(() => engine?.Controller, Host.Worker);
        var real = new RealSink(adapter, target);
        Sink = real;
        Host.Start(real);
        Host.Worker.Send(() =>
        {
            engine = new TypingEngine(
                storage,
                () => new TypingSettings(),
                Host.Field,
                Host.Writer,
                Host.Layouts,
                null,
                adapter.ForegroundAppId,
                adapter.BuiltInPolicy,
                Host.Worker.Post,
                checker,
                new Diduny.Win.Core.Typing.Papuga.NGramScorer(),
                new NoHostCalls(),
                Host.Clock);
            engine.Start();
        });
        real.Engine = engine;
    }

    public KeyboardHook Hook { get; }

    public TypingInputHost Host { get; }

    public IHarnessSink Sink { get; }

    /// <summary>The real controller (S2) behind the adapter the app uses (TypingControllerSink).</summary>
    public static Pipeline WithController(Func<nint> target) => new(target);

    private static KeyboardHook NewHook()
    {
        var hook = new KeyboardHook(_ => { }, output => new KeyboardGestureEngine((Diduny.Win.Core.Time.IDelayScheduler)output, new ShortcutCaptureSession(), output));
        hook.Start();
        return hook;
    }

    public T OnWorker<T>(Func<T> work)
    {
        T result = default!;
        Host.Worker.Send(() => result = work());
        return result;
    }

    public void Dispose()
    {
        if (engine is not null)
        {
            Host.Worker.Send(engine.Stop);
        }

        Host.Dispose();
        Hook.Dispose();
        if (storage is not null && Directory.Exists(storage))
        {
            Directory.Delete(storage, recursive: true);
        }
    }
}

/// <summary>The host calls of the harness engine: nothing is stored.</summary>
internal sealed class NoHostCalls : ITypingHostCalls
{
    public void SetTypingCadenceAverageGap(double gap)
    {
    }

    public void SetCustomAutoReplaceRules(IReadOnlyList<CustomAutoReplaceRule> rules)
    {
    }

    public void AddNeverFixWord(string rawWord)
    {
    }

    public void RemoveNeverFixWord(string rawWord)
    {
    }

    public void RecordReplacement(string text)
    {
    }

    public void ReverseReplacement(string text)
    {
    }

    public void Observe(TypingWordObservation observation)
    {
    }
}

/// <summary>
/// The real controller, fed only with the keys of the harness's own window: a key in any other window is a foreground
/// change for the controller, so it never acts on the user's windows.
/// </summary>
internal sealed class RealSink(TypingControllerSink inner, Func<nint> target) : IHarnessSink
{
    private int keysSeen;
    private int inTarget;

    public TypingEngine? Engine { get; set; }

    public int KeysSeen => Volatile.Read(ref keysSeen);

    public string Outcomes => "-";

    public string Diagnostics => $"{Volatile.Read(ref inTarget)}";

    public void Reset() => Engine?.NoteExternalEdit();

    public void OnKeyDown(TypedKey key)
    {
        Interlocked.Increment(ref keysSeen);
        if (key.Window != target())
        {
            inner.OnContextChanged(TypingContextChange.ForegroundChanged);
            return;
        }

        Interlocked.Increment(ref inTarget);
        inner.OnKeyDown(key);
    }

    public void OnMouseDown(int x, int y) => inner.OnMouseDown(x, y);

    public void OnProposalKey(TypingProposalKey key) => inner.OnProposalKey(key);

    public void OnContextChanged(TypingContextChange change) => inner.OnContextChanged(change);
}

/// <summary>The stub controller (spec 13 section 18.4). Acts only on the harness's own target window.</summary>
internal sealed class StubSink(TypingInputHost host, Func<nint> target, StubMode mode, string? source, string? targetLayout) : IHarnessSink
{
    private readonly StringBuilder buffer = new();
    private readonly List<string> outcomes = [];
    private int keysSeen;

    public int KeysSeen => Volatile.Read(ref keysSeen);

    public string Outcomes
    {
        get
        {
            lock (outcomes)
            {
                return outcomes.Count == 0 ? "-" : string.Join('+', outcomes);
            }
        }
    }

    /// <summary>Counts only: keys in the target window, keys on the source layout, boundaries.</summary>
    public string Diagnostics => $"{inTarget}/{onSource}/{boundaries}";

    private int inTarget;
    private int onSource;
    private int boundaries;

    public void Reset()
    {
        lock (outcomes)
        {
            outcomes.Clear();
        }
    }

    public void OnKeyDown(TypedKey key)
    {
        Interlocked.Increment(ref keysSeen);
        if (key.Window != target())
        {
            buffer.Clear();
            return;
        }

        inTarget++;
        onSource += string.Equals(key.LayoutId, source, StringComparison.Ordinal) ? 1 : 0;
        boundaries += key.Role == TypingKeyRole.Boundary ? 1 : 0;
        switch (key.Role)
        {
            case TypingKeyRole.Text:
                buffer.Append(key.Text);
                break;
            case TypingKeyRole.Backspace or TypingKeyRole.ForwardDelete:
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }

                break;
            case TypingKeyRole.Boundary:
                Boundary(key);
                buffer.Clear();
                break;
            case TypingKeyRole.Reset or TypingKeyRole.Chord:
                buffer.Clear();
                break;
        }
    }

    public void OnMouseDown(int x, int y) => buffer.Clear();

    public void OnProposalKey(TypingProposalKey key)
    {
    }

    public void OnContextChanged(TypingContextChange change) => buffer.Clear();

    private void Boundary(TypedKey key)
    {
        var word = buffer.ToString();
        if (word.Length == 0)
        {
            return;
        }

        var replacement = word;
        string? switchTo = null;
        if (mode == StubMode.Convert)
        {
            if (!string.Equals(key.LayoutId, source, StringComparison.Ordinal) || targetLayout is null)
            {
                return;
            }

            replacement = CharacterMapper.Convert(word, KeyboardLayouts.Map(source!), KeyboardLayouts.Map(targetLayout));
            switchTo = targetLayout;
        }

        var boundary = key.Text;
        var verified = Anchor(word + boundary);
        if (!verified && (boundary != " " || word.Length > 48))
        {
            Record("skipped");
            return;
        }

        var backspaces = new StringInfo(word).LengthInTextElements + new StringInfo(boundary).LengthInTextElements;
        var outcome = host.Writer.Write(new TextWrite(backspaces, replacement + boundary, verified ? replacement + boundary : null));
        Record(outcome.ToString());
        if (switchTo is not null && outcome is not TextWriteOutcome.Failed)
        {
            Record(host.Layouts.SwitchTo(switchTo) ? "switched" : "switch-failed");
        }

        host.Writer.ReleaseHeldKeys();
    }

    private bool Anchor(string expected)
    {
        for (var i = 0; i < 6; i++)
        {
            if (host.Field.TextBeforeCaret(expected.Length + 2) is { } text
                && text.Replace("\r\n", "\r", StringComparison.Ordinal).EndsWith(expected, StringComparison.Ordinal))
            {
                return true;
            }

            Thread.Sleep(5);
        }

        return false;
    }

    private void Record(string outcome)
    {
        lock (outcomes)
        {
            outcomes.Add(outcome);
        }
    }
}

/// <summary>A WinForms window with a plain edit and a password edit (Win32 EDIT, ES_PASSWORD) on its own STA thread.</summary>
internal sealed class HarnessUi : IDisposable
{
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private Form form = null!;

    private HarnessUi()
    {
        thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            form = new Form { Text = "Diduny Papuga harness", Width = 640, Height = 260, StartPosition = FormStartPosition.CenterScreen, TopMost = true };
            Edit = new TextBox { Left = 12, Top = 12, Width = 600, Font = new Font("Segoe UI", 14) };
            Password = new TextBox { Left = 12, Top = 70, Width = 600, UseSystemPasswordChar = true, Font = new Font("Segoe UI", 14) };
            form.Controls.Add(Edit);
            form.Controls.Add(Password);
            form.Shown += (_, _) => ready.Set();
            Application.Run(form);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        FormHandle = Run(() => form.Handle);
    }

    public TextBox Edit { get; private set; } = null!;

    public TextBox Password { get; private set; } = null!;

    public nint FormHandle { get; }

    public static HarnessUi Start() => new();

    public void BringToFront()
    {
        for (var i = 0; i < 5 && Injector.Foreground() != FormHandle; i++)
        {
            Native.ForceForeground(FormHandle);
            Run(() =>
            {
                form.Activate();
                Edit.Focus();
            });
            Thread.Sleep(150);
        }

        Injector.RequireForeground(FormHandle);
    }

    public void Run(Action action) => form.Invoke(action);

    public T Run<T>(Func<T> func) => (T)form.Invoke(func);

    public void Dispose()
    {
        form.BeginInvoke(form.Close);
        thread.Join(TimeSpan.FromSeconds(3));
        ready.Dispose();
    }
}

internal interface ITargetWindow : IDisposable
{
    nint Handle { get; }

    void BringToFront();

    void Close();
}

/// <summary>The harness edit (<see cref="HarnessUi"/>) in a child process of the harness.</summary>
internal sealed class ChildEditWindow : ITargetWindow
{
    private readonly Process process;

    private ChildEditWindow(Process process, nint handle)
    {
        this.process = process;
        Handle = handle;
    }

    public nint Handle { get; }

    public static ChildEditWindow Open()
    {
        var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "window")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        var line = process.StandardOutput.ReadLine() ?? throw new AbortException("the edit window did not start");
        return new ChildEditWindow(process, nint.Parse(line, CultureInfo.InvariantCulture));
    }

    public void BringToFront()
    {
        for (var i = 0; i < 5 && Injector.Foreground() != Handle; i++)
        {
            Native.ForceForeground(Handle);
            Thread.Sleep(200);
        }

        Injector.RequireForeground(Handle);
    }

    public void Close()
    {
        if (!process.HasExited)
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(3000))
            {
                process.Kill();
            }
        }
    }

    public void Dispose()
    {
        Close();
        process.Dispose();
    }
}

/// <summary>A Notepad window the harness opens on a scratch file. Refuses when Notepad already runs, so it never
/// touches the user's own Notepad tabs.</summary>
internal sealed class NotepadWindow : ITargetWindow
{
    private readonly string file;
    private bool closed;

    private NotepadWindow(nint handle, string file)
    {
        Handle = handle;
        this.file = file;
    }

    public nint Handle { get; }

    public static NotepadWindow Open()
    {
        if (Process.GetProcessesByName("notepad").Length > 0)
        {
            throw new AbortException("Notepad is already running; close it first (the harness types only into its own window)");
        }

        var file = Path.Combine(Path.GetTempPath(), $"diduny-papuga-harness-{Environment.ProcessId}.txt");
        File.WriteAllText(file, string.Empty);
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{file}\"") { UseShellExecute = true });
        var deadline = Environment.TickCount64 + 10_000;
        while (Environment.TickCount64 < deadline)
        {
            Thread.Sleep(200);
            // Only the window that shows the harness's own scratch file (another tool may open Notepad meanwhile).
            foreach (var p in Process.GetProcessesByName("notepad"))
            {
                if (p.MainWindowHandle != 0 && IsOurs(p, file))
                {
                    return new NotepadWindow(p.MainWindowHandle, file);
                }
            }
        }

        throw new AbortException("Notepad window did not appear");
    }

    public void BringToFront()
    {
        for (var i = 0; i < 5 && Injector.Foreground() != Handle; i++)
        {
            Native.ForceForeground(Handle);
            Thread.Sleep(300);
        }

        Injector.RequireForeground(Handle);
    }

    /// <summary>Ctrl+S (the empty scratch file), then Ctrl+W closes the harness's tab and with it the window.</summary>
    public void SaveAndClose()
    {
        if (closed)
        {
            return;
        }

        closed = true;
        if (Injector.Foreground() == Handle)
        {
            Injector.SendCtrl(0x1F); // Ctrl+S
            Thread.Sleep(400);
        }

        if (Injector.Foreground() == Handle)
        {
            Injector.SendCtrl(0x11); // Ctrl+W
            Thread.Sleep(800);
        }

        // Kill only a Notepad whose window is still the harness's own scratch file and nothing else.
        foreach (var p in Process.GetProcessesByName("notepad"))
        {
            if (p.MainWindowHandle == Handle && IsOurs(p, file))
            {
                p.Kill();
            }
        }

        try
        {
            File.Delete(file);
        }
        catch (IOException)
        {
        }
    }

    public void Close() => SaveAndClose();

    /// <summary>The window title names the scratch file (compared, never printed).</summary>
    private static bool IsOurs(Process process, string file) =>
        process.MainWindowTitle.Contains(Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase);

    public void Dispose() => SaveAndClose();
}

/// <summary>SendInput of "user" keys (no Diduny marker), one key at a time, only into the expected window.</summary>
internal static class Injector
{
    public static readonly TimeSpan KeyDelay = TimeSpan.FromMilliseconds(int.TryParse(Environment.GetEnvironmentVariable("PAPUGA_KEY_GAP_MS"), out var ms) ? ms : 60);

    public static nint Foreground() => Native.GetForegroundWindow();

    public static void RequireForeground(nint window)
    {
        if (Foreground() != window)
        {
            throw new AbortException("the harness window is not in front; no key was sent");
        }
    }

    public static void SendScanCode(ushort scan, bool shift)
    {
        var inputs = new List<Native.INPUT>();
        if (shift)
        {
            inputs.Add(Native.Scan(0x2A, up: false));
        }

        inputs.Add(Native.Scan(scan, up: false));
        inputs.Add(Native.Scan(scan, up: true));
        if (shift)
        {
            inputs.Add(Native.Scan(0x2A, up: true));
        }

        Native.Send([.. inputs]);
    }

    public static void SendCtrl(ushort scan) =>
        Native.Send([Native.Scan(0x1D, up: false), Native.Scan(scan, up: false), Native.Scan(scan, up: true), Native.Scan(0x1D, up: true)]);

    public static void SendVirtualKeys(ushort vk, int count)
    {
        var inputs = new Native.INPUT[count * 2];
        for (var i = 0; i < count; i++)
        {
            inputs[i * 2] = Native.Vk(vk, up: false);
            inputs[(i * 2) + 1] = Native.Vk(vk, up: true);
        }

        Native.Send(inputs);
    }
}

internal static partial class Native
{
    private const uint InputKeyboard = 1;
    private const uint KeyUp = 0x0002;
    private const uint ScanCode = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    internal struct KEYBDINPUT
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public nuint DwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct INPUT
    {
        [FieldOffset(0)]
        public uint Type;

        [FieldOffset(8)]
        public KEYBDINPUT Ki;
    }

    public static INPUT Scan(ushort scan, bool up) =>
        new() { Type = InputKeyboard, Ki = new KEYBDINPUT { WScan = scan, DwFlags = ScanCode | (up ? KeyUp : 0) } };

    public static INPUT Vk(ushort vk, bool up) =>
        new() { Type = InputKeyboard, Ki = new KEYBDINPUT { WVk = vk, DwFlags = up ? KeyUp : 0 } };

    public static void Send(INPUT[] inputs)
    {
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length)
        {
            throw new AbortException("SendInput refused the keys");
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, [In] INPUT[] inputs, int size);

    /// <summary>The foreground lock lets only the owner of the last input move the foreground: send the unassigned
    /// VK 0xE8 (types nothing), attach to the foreground thread's input and ask.</summary>
    public static void ForceForeground(nint window)
    {
        InputInjector.SendMenuMask();
        var foreground = GetForegroundWindow();
        var foregroundThread = GetWindowThreadProcessId(foreground, 0);
        var current = GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != current && AttachThreadInput(current, foregroundThread, true);
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(current, foregroundThread, false);
            }
        }

        if (GetForegroundWindow() != window && GetWindowRect(window, out var rect) && GetCursorPos(out var saved))
        {
            // A click activates the window under it: our own top-most window's caption. The pointer goes back after.
            SetCursorPos((rect.Left + rect.Right) / 2, rect.Top + 12);
            var down = new MOUSEINPUT_INPUT { Type = 0, Flags = 0x0002 };
            var up = new MOUSEINPUT_INPUT { Type = 0, Flags = 0x0004 };
            SendMouse(1, [down], Marshal.SizeOf<MOUSEINPUT_INPUT>());
            SendMouse(1, [up], Marshal.SizeOf<MOUSEINPUT_INPUT>());
            Thread.Sleep(100);
            SetCursorPos(saved.X, saved.Y);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct MOUSEINPUT_INPUT
    {
        [FieldOffset(0)]
        public uint Type;

        [FieldOffset(20)]
        public uint Flags;
    }

    [LibraryImport("user32.dll", EntryPoint = "SendInput")]
    private static partial uint SendMouse(uint count, [In] MOUSEINPUT_INPUT[] inputs, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out RECT rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, nint processId);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint window);
}
