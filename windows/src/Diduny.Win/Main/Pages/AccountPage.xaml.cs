using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Settings;
using Diduny.Win.Main.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Account (spec 05 section 5), P1 part (features account-sign-in and account-proxy-url): email + 6-digit code sign-in
/// with the Mac error texts and the spec 07 section 3 status rules (wrong code, 429), Google sign-in as an event (the
/// host runs the PKCE flow, spec 07 section 4.3), signed-in view (email, Sign Out), cloud usage (used / limit hours,
/// Refresh), and the proxy URL field in dev and test builds. P4 adds Plan; P6 S5 adds Sign-in methods (Add an email),
/// Telegram and Notifications (<see cref="AccountExtrasView"/>). Privacy and local usage come later.
/// </summary>
public sealed partial class AccountPage : UserControl
{
    private readonly MainWindowServices services;
    private readonly DispatcherQueue dispatcher;
    private readonly CultureInfo culture;
    private readonly BillingSection? billingSection;
    private readonly AccountExtrasView? extrasView;
    private string? pendingEmail;
    private bool busy;
    private bool signInOnly;

    public AccountPage(MainWindowServices services)
    {
        this.services = services;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        InitializeComponent();
        var s = services.Strings;
        culture = CultureInfo.GetCultureInfo(s.Language);
        AutomationProperties.SetName(this, s["Account_Title"]);
        PageTitle.Text = s["Account_Title"];
        PageSubtitle.Text = s["Account_Subtitle"];

        ProxyRow.Title = s["Account_ProxyUrl"];
        AutomationProperties.SetName(ProxyBox, s["Account_ProxyUrl"]);
        if (services.Channel.AllowsEndpointOverride())
        {
            ProxyRow.Visibility = Visibility.Visible;
            ProxyBox.Text = services.Settings.ProxyBaseUrlOverride ?? string.Empty;
            ProxyBox.PlaceholderText = services.Channel.DefaultProxyBaseUrl().ToString().TrimEnd('/');
        }

        GoogleRow.Title = s["Account_GoogleTitle"];
        GoogleRow.Caption = s["Account_GoogleCaption"];
        GoogleButtonText.Text = s["Account_GoogleButton"];
        AutomationProperties.SetName(GoogleButton, s["Account_GoogleButton"]);
        EmailBox.PlaceholderText = s["Account_EmailPlaceholder"];
        AutomationProperties.SetName(EmailBox, s["Account_EmailName"]);
        SendCodeButton.Content = s["Account_SendCode"];

        CodeRow.Caption = s["Account_CodeCaption"];
        CodeBox.PlaceholderText = s["Account_CodePlaceholder"];
        AutomationProperties.SetName(CodeBox, s["Account_CodeName"]);
        VerifyButton.Content = s["Account_Verify"];
        ResendButton.Content = s["Account_ResendCode"];
        ChangeEmailButton.Content = s["Account_ChangeEmail"];

        CredentialsText.Text = s["Account_Credentials"];
        SignOutButton.Content = s["Account_SignOut"];

        UsageHeading.Text = s["Account_CloudUsage"];
        RefreshRow.Title = s["Account_Refresh"];
        RefreshButtonText.Text = s["Account_Refresh"];
        QuotaRow.Title = s["Account_QuotaUsedUp"];
        QuotaRow.Caption = s["Account_QuotaUsedUpCaption"];
        UpgradeButton.Content = s["Account_Upgrade"];
        // P6 S5: Sign-in methods, Telegram, Notifications.
        if (services.AccountExtras is { } extras)
        {
            extrasView = new AccountExtrasView(services, extras);
            ExtrasHost.Content = extrasView;
        }

        if (services.Billing is { } billing)
        {
            billingSection = new BillingSection(services, billing);
            BillingHost.Content = billingSection;
        }
        AutomationProperties.SetName(RefreshButton, s["Account_Refresh"]);

        services.Account.Changed += (_, _) => dispatcher.TryEnqueue(Render);
        ActualThemeChanged += (_, _) => Render();
        Render();
        if (services.Account.SignedIn)
        {
            _ = services.Account.RefreshUsageAsync();
        }
    }

    /// <summary>
    /// <c>diduny://billing</c> (and the quota Upgrade button): shows the Plan group with that offer in review (P4).
    /// </summary>
    public void ShowBilling(Core.Billing.BillingSelection selection)
    {
        if (billingSection is null)
        {
            return;
        }

        billingSection.ShowSelection(selection);
        billingSection.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
    }

    /// <summary>The setup guide's Sign in card (spec 05 section 4): only the sign-in and signed-in rows, no title or usage.</summary>
    public void ShowSignInOnly()
    {
        signInOnly = true;
        PageTitle.Visibility = PageSubtitle.Visibility = ProxyRow.Visibility = BillingHost.Visibility = ExtrasHost.Visibility = Visibility.Collapsed;
        Root.Padding = new Thickness(0);
        Render();
    }

    /// <summary>
    /// P6 S5: the main window was activated while Account is on screen (Q42: no timer). Reads the Telegram link again,
    /// so a link made in Telegram shows without reopening the page.
    /// </summary>
    public void OnWindowActivated()
    {
        if (!signInOnly && IsLoaded)
        {
            extrasView?.Refresh();
        }
    }

    /// <summary>"Continue with Google": the host runs the loopback PKCE flow (spec 07 section 4.3) and signs in.</summary>
    public event Action? GoogleSignInRequested;

    private void Render()
    {
        var account = services.Account;
        var s = services.Strings;
        var signedIn = account.SignedIn;
        if (signedIn)
        {
            pendingEmail = null;
        }

        SignedOutPanel.Visibility = !signedIn && pendingEmail is null ? Visibility.Visible : Visibility.Collapsed;
        CodePanel.Visibility = !signedIn && pendingEmail is not null ? Visibility.Visible : Visibility.Collapsed;
        SignedInPanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        UsageGroup.Visibility = signedIn && !signInOnly ? Visibility.Visible : Visibility.Collapsed;
        // OPEN-QUESTION: spec 05 does not say whether Google sign-in ships in P1; the row shows when the host says it is available.
        GoogleRow.Visibility = account.GoogleAvailable ? Visibility.Visible : Visibility.Collapsed;
        EmailRow.Title = s[account.GoogleAvailable ? "Account_EmailTitle" : "Account_EmailTitleOnly"];

        if (pendingEmail is not null)
        {
            CodeRow.Title = string.Format(culture, s["Account_CodeTitle"], pendingEmail);
        }

        var email = account.Email;
        EmailText.Text = string.IsNullOrEmpty(email) ? s["Account_SignedIn"] : email;
        AvatarLetter.Text = string.IsNullOrEmpty(email) ? "?" : email[..1].ToUpper(culture);

        RenderUsage();
        UpdateButtons();
    }

    private void RenderUsage()
    {
        var s = services.Strings;
        QuotaRow.Visibility = Visibility.Collapsed;
        if (services.Account.Usage is not { } usage)
        {
            UsageRow.Title = s["Account_UsageUnavailable"];
            UsageBar.Visibility = Visibility.Collapsed;
            UsageLeftText.Visibility = Visibility.Collapsed;
            return;
        }

        if (usage.Unlimited)
        {
            UsageRow.Title = s["Account_Unlimited"];
            UsageBar.Visibility = Visibility.Collapsed;
            UsageLeftText.Visibility = Visibility.Collapsed;
            return;
        }

        var limit = usage.EffectiveLimitHours;
        var percent = limit > 0 ? Math.Min(usage.UsedHours / limit, 1) : 1;
        UsageRow.Title = string.Format(culture, s["Account_UsageUsed"], usage.UsedHours.ToString("0.0", culture), limit.ToString("0", culture));
        UsageBar.Visibility = Visibility.Visible;
        UsageBar.Value = percent;
        UsageLeftText.Visibility = Visibility.Visible;
        UsageLeftText.Text = string.Format(culture, s["Account_UsageLeft"], Math.Max(0, limit - usage.UsedHours).ToString("0.0", culture));

        // Port of: AccountSettingsView.usageProgressColor: ok under 50%, warn under 80%, else no.
        var brush = ThemeBrushes.Get(this, percent < 0.5 ? "OkBrush" : percent < 0.8 ? "WarnBrush" : "NoBrush");
        // P4: no cloud time left this month shows the path to payment (00-plan P4 exit check).
        QuotaRow.Visibility = usage.UsedHours >= limit && billingSection is not null ? Visibility.Visible : Visibility.Collapsed;
        UsageBar.Foreground = brush;
        UsageLeftText.Foreground = brush;
    }

    private void UpdateButtons()
    {
        SendCodeButton.IsEnabled = !busy && SignInInput.IsValidEmail(EmailBox.Text.Trim());
        VerifyButton.IsEnabled = !busy && SignInInput.IsCompleteCode(CodeBox.Text);
        ResendButton.IsEnabled = !busy;
        GoogleButton.IsEnabled = !busy;
        Busy.IsActive = busy;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(string? text)
    {
        ErrorText.Text = text ?? string.Empty;
        ErrorText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private string ErrorFor(AccountCallResult result, string fallbackKey) => services.Strings[result switch
    {
        AccountCallResult.InvalidEmail => "Account_ErrorInvalidEmail",
        AccountCallResult.WrongCode => "Account_ErrorWrongCode",
        AccountCallResult.TooManyAttempts => "Account_ErrorTooMany",
        _ => fallbackKey,
    }];

    private async Task RunAsync(Func<Task> action)
    {
        busy = true;
        ShowError(null);
        UpdateButtons();
        try
        {
            await action();
        }
        finally
        {
            busy = false;
            Render();
        }
    }

    private async void OnSendCode(object sender, RoutedEventArgs e) => await SendCodeAsync();

    private async Task SendCodeAsync()
    {
        var email = EmailBox.Text.Trim();
        if (busy || !SignInInput.IsValidEmail(email))
        {
            ShowError(services.Strings["Account_ErrorInvalidEmail"]);
            return;
        }

        await RunAsync(async () =>
        {
            var result = await services.Account.SendCodeAsync(email);
            Log.Ui.Info($"send code result={result}");
            if (result == AccountCallResult.Ok)
            {
                pendingEmail = email;
                CodeBox.Text = string.Empty;
            }
            else
            {
                ShowError(ErrorFor(result, "Account_ErrorSend"));
            }
        });
        if (pendingEmail is not null)
        {
            CodeBox.Focus(FocusState.Programmatic);
        }
    }

    private async void OnVerify(object sender, RoutedEventArgs e) => await VerifyAsync();

    private async Task VerifyAsync()
    {
        var code = CodeBox.Text;
        if (busy || pendingEmail is not { } email || !SignInInput.IsCompleteCode(code))
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await services.Account.VerifyCodeAsync(email, code);
            Log.Ui.Info($"verify code result={result}");
            if (result == AccountCallResult.Ok)
            {
                pendingEmail = null;
                EmailBox.Text = string.Empty;
                CodeBox.Text = string.Empty;
                _ = services.Account.RefreshUsageAsync();
            }
            else
            {
                ShowError(ErrorFor(result, "Account_ErrorWrongCode"));
            }
        });
    }

    private async void OnResend(object sender, RoutedEventArgs e)
    {
        if (busy || pendingEmail is not { } email)
        {
            return;
        }

        await RunAsync(async () =>
        {
            CodeBox.Text = string.Empty;
            var result = await services.Account.SendCodeAsync(email);
            if (result != AccountCallResult.Ok)
            {
                ShowError(ErrorFor(result, "Account_ErrorResend"));
            }
        });
    }

    private void OnChangeEmail(object sender, RoutedEventArgs e)
    {
        pendingEmail = null;
        CodeBox.Text = string.Empty;
        ShowError(null);
        Render();
        EmailBox.Focus(FocusState.Programmatic);
    }

    private async void OnSignOut(object sender, RoutedEventArgs e) => await RunAsync(services.Account.SignOutAsync);

    private void OnUpgrade(object sender, RoutedEventArgs e) =>
        ShowBilling(new Core.Billing.BillingSelection(Core.Billing.BillingProduct.Pro, Core.Billing.BillingInterval.Monthly, Core.Billing.BillingPaymentMode.Recurring));

    private async void OnRefresh(object sender, RoutedEventArgs e) => await RunAsync(services.Account.RefreshUsageAsync);

    private void OnGoogleClick(object sender, RoutedEventArgs e)
    {
        ShowError(null);
        GoogleSignInRequested?.Invoke();
    }

    private void OnEmailChanged(object sender, TextChangedEventArgs e) => UpdateButtons();

    private void OnEmailKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = SendCodeAsync();
        }
    }

    /// <summary>Only digits, at most six; the code is checked when the sixth digit is typed (as on the Mac).</summary>
    private void OnCodeChanged(object sender, TextChangedEventArgs e)
    {
        var normalized = SignInInput.NormalizeCode(CodeBox.Text);
        if (normalized != CodeBox.Text)
        {
            CodeBox.Text = normalized;
            CodeBox.SelectionStart = normalized.Length;
            return;
        }

        UpdateButtons();
        if (SignInInput.IsCompleteCode(normalized))
        {
            _ = VerifyAsync();
        }
    }

    private void OnCodeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = VerifyAsync();
        }
    }

    private void OnProxyCommitted(object sender, RoutedEventArgs e) => CommitProxy();

    private void OnProxyKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitProxy();
        }
    }

    private void CommitProxy()
    {
        if (services.Channel.AllowsEndpointOverride() && services.Settings.ProxyBaseUrlOverride != (string.IsNullOrWhiteSpace(ProxyBox.Text) ? null : ProxyBox.Text.Trim()))
        {
            services.Settings.ProxyBaseUrlOverride = ProxyBox.Text;
            Log.Ui.Info($"proxy url override set={services.Settings.ProxyBaseUrlOverride is not null}");
        }
    }
}
