using Diduny.Win.Core.Settings;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;

namespace Diduny.Win.Main;

/// <summary>
/// Dev-only harness: the main window on the in-memory fakes, for screenshots and manual checks. The host calls
/// <see cref="Show"/> when it starts with <c>--main-demo</c>, instead of its normal start. Settings go to a throw-away
/// folder, so the user's settings.json is not touched. Arguments:
/// <list type="bullet">
/// <item><c>--theme=light|dark</c> (default: follow Windows)</item>
/// <item><c>--lang=en|uk</c> (default: the system language)</item>
/// <item><c>--section=recordings|general|account|modes|modes-meeting|languages|meetings|audio|about|billing</c> (default: recordings);
/// P8: <c>overview|typing|typing-test|vocabulary|vocabulary-decisions</c>; P9: <c>batches|batch-composer|group|youtube</c>
/// (<c>--no-model</c>)</item>
/// <item><c>--empty</c> (no recordings), <c>--signed-out</c>, <c>--mic-denied</c>, <c>--quota-used</c></item>
/// <item><c>--billing=offline|free|pro</c> (default: offline, as the Mac reference)</item>
/// <item><c>--no-email</c>, <c>--telegram</c>, <c>--telegram-off</c> (P6 S5 Account groups)</item>
/// <item><c>--google</c> (a linked Google account), <c>--google-waiting</c> (the Google waiting row)</item>
/// <item><c>--detail=meeting|translation|recovery</c> (open that row in the detail pane)</item>
/// </list>
/// </summary>
public static class MainWindowDemo
{
    public const string Flag = "--main-demo";

    public static bool IsRequested(IEnumerable<string> args) => args.Contains(Flag);

    public static MainWindow Show(string[] args)
    {
        string? Value(string name) => args.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];

        var folder = Path.Combine(Path.GetTempPath(), "diduny-main-demo");
        Directory.CreateDirectory(folder);
        var settingsPath = Path.Combine(folder, "settings.json");
        File.Delete(settingsPath);
        // Dev only: a crash of the demo leaves its stack in the demo folder (no user data is involved).
        Application.Current.UnhandledException += (_, e) => File.WriteAllText(Path.Combine(folder, "crash.txt"), e.Exception.ToString());
        var settings = SettingsStore.Load(settingsPath);
        settings.AppLanguage = Value("--lang") ?? "system";
        var strings = new Localizer(settings.AppLanguage);

        // P6 S5: --no-email (account made through Telegram), --telegram (linked), --telegram-off (bot, not linked).
        var account = new FakeAccountSource(signedIn: !args.Contains("--signed-out"), quotaUsed: args.Contains("--quota-used"));
        if (args.Contains("--no-email"))
        {
            account.SetEmail(null);
        }

        // Google and Telegram sign-in: --google (a linked Google account), --google-waiting (the browser is open).
        if (args.Contains("--google"))
        {
            account.Google = new Core.Session.GoogleAccount("tester@example.com", "Olena Kovalenko", null);
        }

        account.IsWaitingForGoogle = args.Contains("--google-waiting");
        if (args.Contains("--telegram"))
        {
            account.TelegramUsername = "olena_test";
        }

        var extras = new FakeAccountExtrasSource(
            args.Contains("--telegram") ? new Core.Session.TelegramLink(true, "olena_test")
            : args.Contains("--telegram-off") ? new Core.Session.TelegramLink(false) : null)
        {
            EmailAdded = account.SetEmail,
        };
        var services = new MainWindowServices
        {
            Strings = strings,
            Settings = settings,
            Channel = AppChannel.Dev,
            Recordings = new FakeRecordingsSource(folder, empty: args.Contains("--empty")),
            Account = account,
            AccountExtras = extras,
            Billing = new FakeBillingService(Value("--billing") ?? "offline"),
            Microphones = new FakeMicrophoneList(),
            MicrophonePermission = new FakeMicrophonePermission(args.Contains("--mic-denied") ? false : true),
            Startup = new FakeStartupRegistration(),
            Clipboard = new NativeTextClipboard(),
        };

        var window = new MainWindow(strings);
        window.Theme = Value("--theme") switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        window.UsePages(services);
        if (window.RecordingsPage is { } demoRecordings) // P7 C: demo events for the calendar presentation
        {
            demoRecordings.CalendarConnection = new Pages.Recordings.DemoCalendarConnection(DateTimeOffset.Now);
        }

        Typing.TypingPagesDemo.Use(window, services, folder, window.ShowSection); // P8 S4
        window.ShowsProBadge = true;
        window.ShowSection(Value("--section") switch
        {
            "general" => MainSection.General,
            "account" or "billing" => MainSection.Account,
            "about" => MainSection.About,
            "modes" => MainSection.Modes,
            "languages" => MainSection.Languages,
            "modes-meeting" => MainSection.Modes,
            "modes-dictation" => MainSection.Modes,
            "vocabulary" or "vocabulary-decisions" => MainSection.Vocabulary,
            "overview" => MainSection.Overview, // P8 S4
            "typing" or "typing-test" => MainSection.Typing, // P8 S4
            "meetings" or "audio" => MainSection.Meetings,
            _ => MainSection.Recordings,
        });
        Typing.TypingPagesDemo.Open(Value("--section")); // P8 S4
        Pages.Batches.BatchesDemo.Use(window, (FakeRecordingsSource)services.Recordings, strings, args, Value("--section")); // P9 batches
        if (Value("--section") == "billing")
        {
            // diduny://billing as the host routes it.
            window.AccountPage?.ShowBilling(Core.Billing.BillingSelection.Parse("diduny://billing")!);
        }

        if (Value("--section") == "audio")
        {
            window.MeetingsPage?.ShowAudio(true);
        }

        if (Value("--section") == "modes-meeting" && window.ModesPage is { } modes)
        {
            modes.Expand(Core.Shortcuts.ShortcutAction.Meeting);
        }

        if (Value("--section") == "modes-dictation" && window.ModesPage is { } dictationModes)
        {
            dictationModes.Expand(Core.Shortcuts.ShortcutAction.Dictation);
        }
        // --detail=meeting|translation|recovery opens that demo row in the detail pane.
        if (Value("--detail") is { } detailKind && window.RecordingsPage is { } recordings)
        {
            var row = services.Recordings.Items.FirstOrDefault(i => detailKind switch
            {
                "translation" => i.Kind == Core.Presentation.RecordingRowKind.Translation,
                "recovery" => i.Status == Core.Presentation.RecordingRowStatus.NeedsRecovery,
                _ => i.Chapters is { Count: > 0 },
            });
            if (row is not null)
            {
                recordings.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => recordings.OpenDetail(row.Id));
            }
        }

        window.StartRecordingRequested += () => Core.Logging.Log.Ui.Info($"demo: start recording");
        // The demo exits on Close instead of hiding to the tray (it has no tray).
        window.IsExiting = true;
        window.Closed += (_, _) => Application.Current.Exit();
        window.ShowAndActivate();
        return window;
    }
}
