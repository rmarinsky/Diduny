using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// P6 S5 (spec 11 sections 10.1-10.4): the signed-in Account groups between the account card and Plan.
/// Port of: SignInMethodsSection (Diduny/Features/Settings/GoogleAccountViews.swift, without the Google row: Q38),
/// TelegramSettingsSection and NotificationsSettingsSection (Diduny/Features/Settings/). The controls are built once and
/// updated, so a typed address or code survives a re-render.
/// </summary>
public sealed partial class AccountExtrasView : StackPanel
{
    private readonly MainWindowServices services;
    private readonly IAccountExtrasSource source;
    private readonly Localizer s;
    private readonly CultureInfo culture;
    private readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();

    private readonly StackPanel signInGroup = new();
    private readonly SettingsRow emailCodeRow;
    private readonly TextBlock emailOn;
    private readonly AddEmailRow addEmail;

    private readonly StackPanel telegramGroup = new();
    private readonly SettingsRow telegramRow;
    private readonly ProgressRing telegramSpinner;
    private readonly Button connectButton;
    private readonly Button disconnectButton;
    private readonly TextBlock telegramError;
    private bool telegramWorking;

    private readonly StackPanel notificationsGroup = new();
    private readonly Dictionary<NotificationKind, ToggleSwitch> switches = [];
    private readonly TextBlock notificationsError;
    private bool settingSwitches;
    private bool notificationsShown;

    public AccountExtrasView(MainWindowServices services, IAccountExtrasSource source)
    {
        this.services = services;
        this.source = source;
        s = services.Strings;
        culture = CultureInfo.GetCultureInfo(s.Language);

        // 2. Sign-in methods: "Email code · On", or Add an email for an account without one.
        // OPEN-QUESTION Q38: no Google row (no endpoint to link Google to a signed-in account in spec 07).
        signInGroup.Children.Add(GroupHeading(s["Account_SignInMethods"]));
        emailOn = Body(s["Account_On"]);
        emailOn.Loaded += (_, _) => emailOn.Foreground = ThemeBrushes.Get(emailOn, "OkBrush");
        emailOn.ActualThemeChanged += (_, _) => emailOn.Foreground = ThemeBrushes.Get(emailOn, "OkBrush");
        emailCodeRow = new SettingsRow { Title = s["Account_EmailCode"], ShowsHairline = false };
        emailCodeRow.Controls.Add(emailOn);
        AutomationProperties.SetAutomationId(emailCodeRow, "account.emailCode");
        addEmail = new AddEmailRow(s, source, "Account_AddEmailReason", "account");
        signInGroup.Children.Add(emailCodeRow);
        signInGroup.Children.Add(addEmail);
        AutomationProperties.SetAutomationId(signInGroup, "account.signInMethods");

        // 3. Telegram, when the server has a bot.
        telegramGroup.Children.Add(GroupHeading(s["Account_Telegram"]));
        telegramSpinner = new ProgressRing { Width = 16, Height = 16, IsActive = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        connectButton = new Button { Content = s["Account_TelegramConnect"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(connectButton, "account.linkTelegram");
        connectButton.Click += (_, _) => _ = ConnectTelegramAsync();
        disconnectButton = new Button { Content = s["Account_TelegramDisconnect"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(disconnectButton, "account.unlinkTelegram");
        disconnectButton.Click += (_, _) => _ = DisconnectTelegramAsync();
        telegramRow = new SettingsRow { Title = s["Account_TelegramBot"], ShowsHairline = false };
        telegramRow.Controls.Add(telegramSpinner);
        telegramRow.Controls.Add(connectButton);
        telegramRow.Controls.Add(disconnectButton);
        telegramError = ErrorLine();
        telegramGroup.Children.Add(telegramRow);
        telegramGroup.Children.Add(telegramError);
        AutomationProperties.SetAutomationId(telegramGroup, "account.telegram");

        // 4. Notifications, when Telegram is linked.
        notificationsGroup.Children.Add(GroupHeading(s["Account_Notifications"]));
        foreach (var kind in NotificationPrefsService.AllKinds)
        {
            var name = NotificationKey(kind);
            var toggle = Switch(s[name], on => _ = source.SetNotificationAsync(kind, on), () => settingSwitches);
            AutomationProperties.SetAutomationId(toggle, "notifications." + NotificationPrefsService.Key(kind));
            var row = new SettingsRow { Title = s[name], Caption = s[name + "Caption"], ShowsHairline = kind != NotificationPrefsService.AllKinds[^1] };
            row.Controls.Add(toggle);
            switches[kind] = toggle;
            notificationsGroup.Children.Add(row);
        }

        notificationsError = ErrorLine();
        notificationsGroup.Children.Add(notificationsError);
        AutomationProperties.SetAutomationId(notificationsGroup, "account.notifications");

        Children.Add(signInGroup);
        Children.Add(telegramGroup);
        Children.Add(notificationsGroup);

        source.Changed += (_, _) => dispatcher.TryEnqueue(Render);
        services.Account.Changed += (_, _) => dispatcher.TryEnqueue(Render);
        Loaded += (_, _) => Refresh();
        Render();
    }

    /// <summary>
    /// Page load and main-window activation (Mac: on appear and on didBecomeActive; no timer, Q42): the link completes
    /// in Telegram, so read it again when the user comes back. Also reads the account (another PC may have added the email).
    /// </summary>
    public void Refresh()
    {
        // OPEN-QUESTION Q42: read on page load and on main-window activation; no polling.
        if (!services.Account.SignedIn)
        {
            return;
        }

        _ = source.RefreshAccountAsync();
        _ = source.RefreshTelegramAsync();
    }

    private static string NotificationKey(NotificationKind kind) => kind switch
    {
        NotificationKind.QuotaLow => "Account_NotifyQuotaLow",
        NotificationKind.QuotaExhausted => "Account_NotifyQuotaExhausted",
        NotificationKind.BillingFailed => "Account_NotifyBillingFailed",
        NotificationKind.SubscriptionEnding => "Account_NotifySubscriptionEnding",
        _ => "Account_NotifyNews",
    };

    private static TextBlock ErrorLine()
    {
        var line = Meta(string.Empty);
        line.Margin = new Thickness(0, 9, 0, 9);
        line.TextTrimming = TextTrimming.None;
        line.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(line, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        line.Loaded += (_, _) => line.Foreground = ThemeBrushes.Get(line, "NoBrush");
        line.ActualThemeChanged += (_, _) => line.Foreground = ThemeBrushes.Get(line, "NoBrush");
        return line;
    }

    private static void SetError(TextBlock line, string? text)
    {
        line.Text = text ?? string.Empty;
        line.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Render()
    {
        var signedIn = services.Account.SignedIn;
        Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;

        var email = services.Account.Email;
        emailCodeRow.Visibility = email is null ? Visibility.Collapsed : Visibility.Visible;
        emailCodeRow.Caption = email is null ? null : string.Format(culture, s["Account_EmailCodeCaption"], email);
        addEmail.Visibility = email is null ? Visibility.Visible : Visibility.Collapsed;

        var link = signedIn ? source.Telegram : null;
        telegramGroup.Visibility = link is null ? Visibility.Collapsed : Visibility.Visible;
        if (link is not null)
        {
            telegramRow.Caption = !link.Linked
                ? s["Account_TelegramCaption"]
                : link.Username is { } username
                    ? string.Format(culture, s["Account_TelegramLinkedCaption"], username)
                    : s["Account_TelegramLinkedCaptionNoName"];
        }

        // Mac: a spinner next to Connect while a call runs; Disconnect is disabled.
        telegramSpinner.IsActive = telegramWorking && link?.Linked != true;
        telegramSpinner.Visibility = telegramSpinner.IsActive ? Visibility.Visible : Visibility.Collapsed;
        connectButton.Visibility = link?.Linked == true ? Visibility.Collapsed : Visibility.Visible;
        disconnectButton.Visibility = link?.Linked == true ? Visibility.Visible : Visibility.Collapsed;
        connectButton.IsEnabled = disconnectButton.IsEnabled = !telegramWorking;

        var linked = link?.Linked == true;
        notificationsGroup.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        if (linked && !notificationsShown)
        {
            _ = source.RefreshNotificationsAsync();
        }

        notificationsShown = linked;
        var prefs = source.NotificationPrefs;
        settingSwitches = true;
        foreach (var (kind, toggle) in switches)
        {
            toggle.IsEnabled = prefs is not null;
            toggle.IsOn = prefs is not null && prefs.TryGetValue(kind, out var on) && on;
        }

        settingSwitches = false;
        SetError(notificationsError, source.NotificationsFailed ? s["Account_NotificationsError"] : null);
    }

    private async Task ConnectTelegramAsync()
    {
        await RunTelegramAsync(async () =>
        {
            if (await source.CreateTelegramLinkAsync() is not { } url)
            {
                return false;
            }

            // Only an https://t.me link reaches here (AuthService.CreateTelegramLinkCodeAsync); it is never logged.
            _ = Windows.System.Launcher.LaunchUriAsync(url);
            Log.Ui.Info($"telegram link opened in the browser");
            return true;
        }, "Account_TelegramConnectError");
    }

    private Task DisconnectTelegramAsync() => RunTelegramAsync(source.DisconnectTelegramAsync, "Account_TelegramDisconnectError");

    private async Task RunTelegramAsync(Func<Task<bool>> action, string errorKey)
    {
        if (telegramWorking)
        {
            return;
        }

        telegramWorking = true;
        SetError(telegramError, null);
        Render();
        bool ok;
        try
        {
            ok = await action();
        }
        finally
        {
            telegramWorking = false;
            Render();
        }

        SetError(telegramError, ok ? null : s[errorKey]);
    }
}
