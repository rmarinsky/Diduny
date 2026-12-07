using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Session;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using static Diduny.Win.Main.Pages.SettingsLayout;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages;

// Port of: AccountSignInView (Diduny/Features/Settings/AccountSignInView.swift)
/// <summary>
/// The sign-in rows that the Account page and the setup guide's Sign in screen share (spec 05 sections 4 and 5, spec 07
/// sections 4.1, 4.3, 4.5). Signed out: Telegram (the bot sends a code), Google (or its waiting row), then the email code.
/// After the email was sent: the code row. Signed in: the Google photo or the first letter, the Google name, the email or
/// the Telegram username, where the credentials are, Sign Out. The controls are built once and updated, so typed text
/// survives a re-render. Never logs an email, a name, a code or a link.
/// </summary>
public sealed partial class SignInView : StackPanel
{
    /// <summary>Mac <c>Color(red: 0.11, green: 0.52, blue: 0.78)</c>, the Telegram button tint.</summary>
    private static readonly Windows.UI.Color TelegramBlue = Windows.UI.Color.FromArgb(0xFF, 0x1C, 0x85, 0xC7);

    private readonly MainWindowServices services;
    private readonly IAccountSource account;
    private readonly Localizer s;
    private readonly CultureInfo culture;
    private readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();

    private readonly StackPanel signedOutPanel = new();
    private readonly SettingsRow telegramRow;
    private readonly Button telegramButton;
    private readonly SettingsRow telegramCodeRow;
    private readonly TextBox telegramCodeBox;
    private readonly SettingsRow googleRow;
    private readonly Button googleButton;
    private readonly SettingsRow googleWaitingRow;
    private readonly SettingsRow emailRow;
    private readonly TextBox emailBox;
    private readonly Button sendCodeButton;

    private readonly StackPanel codePanel = new() { Visibility = Visibility.Collapsed };
    private readonly SettingsRow codeRow;
    private readonly TextBox codeBox;
    private readonly Button verifyButton;
    private readonly Button resendButton;

    private readonly Grid signedInPanel = new() { ColumnSpacing = 12, Padding = new Thickness(0, 9, 0, 9), Visibility = Visibility.Collapsed };
    private readonly TextBlock avatarLetter;
    private readonly Ellipse avatarPhoto = new() { Width = 30, Height = 30, Visibility = Visibility.Collapsed };
    private readonly TextBlock nameText;
    private readonly TextBlock accountText;

    private readonly ProgressRing busyRing;
    private readonly TextBlock errorText;

    private string? pendingEmail;

    /// <summary>A Telegram sign-in waiting for the code the bot sent.</summary>
    private MessengerSignIn? telegramLogin;
    private string? shownPhoto;
    private bool busy;

    public SignInView(MainWindowServices services)
    {
        this.services = services;
        account = services.Account;
        s = services.Strings;
        culture = CultureInfo.GetCultureInfo(s.Language);

        // Telegram first: the bot sends a code, typed here. Google and email stay below.
        telegramButton = new Button { Style = Style("BrandAccentButtonStyle"), Content = IconLabel("", s["Account_TelegramSignInButton"]) };
        TintTelegram(telegramButton);
        AutomationProperties.SetName(telegramButton, s["Account_TelegramSignInButton"]);
        AutomationProperties.SetAutomationId(telegramButton, "account.telegram");
        telegramButton.Click += (_, _) => _ = StartTelegramAsync();
        telegramRow = new SettingsRow { Title = s["Account_TelegramSignInTitle"], Caption = s["Account_TelegramSignInCaption"] };
        telegramRow.Controls.Add(telegramButton);

        telegramCodeBox = new TextBox { Width = 140, PlaceholderText = s["Account_TelegramCodePlaceholder"], MaxLength = 12, InputScope = Scope(InputScopeNameValue.Number) };
        AutomationProperties.SetName(telegramCodeBox, s["Account_TelegramCodeName"]);
        AutomationProperties.SetAutomationId(telegramCodeBox, "account.telegramCode");
        telegramCodeBox.TextChanged += (_, _) => OnTelegramCodeChanged();
        var telegramReopen = Chip(s["Account_TelegramReopen"], "account.telegramReopen", () =>
        {
            if (telegramLogin is { } login)
            {
                OpenTelegram(login.Url);
            }
        });
        var telegramCancel = Chip(s["Account_Cancel"], "account.telegramCancel", () =>
        {
            telegramLogin = null;
            telegramCodeBox.Text = string.Empty;
            ShowError(null);
            Render();
        });
        telegramCodeRow = new SettingsRow { Title = s["Account_TelegramCodeTitle"], Caption = s["Account_TelegramCodeCaption"], Visibility = Visibility.Collapsed };
        telegramCodeRow.Controls.Add(telegramCodeBox);
        telegramCodeRow.Controls.Add(telegramReopen);
        telegramCodeRow.Controls.Add(telegramCancel);

        googleButton = GoogleButton(s["Account_GoogleButton"], "account.google", () => _ = SignInWithGoogleAsync());
        googleRow = new SettingsRow { Title = s["Account_GoogleTitle"], Caption = s["Account_GoogleCaption"] };
        googleRow.Controls.Add(googleButton);
        googleWaitingRow = GoogleWaitingRow(services);

        emailBox = new TextBox { Width = 200, PlaceholderText = s["Account_EmailPlaceholder"], InputScope = Scope(InputScopeNameValue.EmailSmtpAddress) };
        AutomationProperties.SetName(emailBox, s["Account_EmailName"]);
        AutomationProperties.SetAutomationId(emailBox, "account.email");
        emailBox.TextChanged += (_, _) => UpdateButtons();
        emailBox.KeyDown += (_, e) => OnEnter(e, () => _ = SendCodeAsync());
        sendCodeButton = new Button { Content = s["Account_SendCode"], Style = Style("BrandAccentButtonStyle"), IsEnabled = false };
        AutomationProperties.SetAutomationId(sendCodeButton, "account.sendCode");
        sendCodeButton.Click += (_, _) => _ = SendCodeAsync();
        emailRow = new SettingsRow { Title = s["Account_EmailTitle"], ShowsHairline = false };
        emailRow.Controls.Add(emailBox);
        emailRow.Controls.Add(sendCodeButton);

        signedOutPanel.Children.Add(telegramRow);
        signedOutPanel.Children.Add(telegramCodeRow);
        signedOutPanel.Children.Add(googleRow);
        signedOutPanel.Children.Add(googleWaitingRow);
        signedOutPanel.Children.Add(emailRow);

        // The code sent to the email.
        codeBox = new TextBox { Width = 140, PlaceholderText = s["Account_CodePlaceholder"], MaxLength = 12, InputScope = Scope(InputScopeNameValue.Number) };
        AutomationProperties.SetName(codeBox, s["Account_CodeName"]);
        AutomationProperties.SetAutomationId(codeBox, "account.otp");
        codeBox.TextChanged += (_, _) => OnCodeChanged();
        codeBox.KeyDown += (_, e) => OnEnter(e, () => _ = VerifyAsync());
        verifyButton = new Button { Content = s["Account_Verify"], Style = Style("BrandAccentButtonStyle"), IsEnabled = false };
        AutomationProperties.SetAutomationId(verifyButton, "account.verify");
        verifyButton.Click += (_, _) => _ = VerifyAsync();
        codeRow = new SettingsRow { Caption = s["Account_CodeCaption"] };
        codeRow.Controls.Add(codeBox);
        codeRow.Controls.Add(verifyButton);
        resendButton = Chip(s["Account_ResendCode"], "account.resend", () => _ = ResendAsync());
        var changeEmail = Chip(s["Account_ChangeEmail"], "account.changeEmail", ChangeEmail);
        var codeButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 9, 0, 9) };
        codeButtons.Children.Add(resendButton);
        codeButtons.Children.Add(changeEmail);
        codePanel.Children.Add(codeRow);
        codePanel.Children.Add(codeButtons);

        // Signed in: the Google photo (or the first letter), the name, the email or Telegram username, Sign Out.
        signedInPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        signedInPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        signedInPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetAutomationId(signedInPanel, "account.signedIn");
        var circle = new Ellipse { Width = 30, Height = 30 };
        avatarLetter = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var avatar = new Grid { Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center };
        avatar.Children.Add(circle);
        avatar.Children.Add(avatarLetter);
        avatar.Children.Add(avatarPhoto);
        AutomationProperties.SetAccessibilityView(avatar, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        void Paint()
        {
            circle.Fill = ThemeBrushes.Get(avatar, "TintBrush");
            avatarLetter.Foreground = ThemeBrushes.Get(avatar, "TextBrush");
        }

        avatar.Loaded += (_, _) => Paint();
        avatar.ActualThemeChanged += (_, _) => Paint();
        nameText = new TextBlock { Style = Style("BodyTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        accountText = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(nameText);
        texts.Children.Add(accountText);
        texts.Children.Add(Meta(s["Account_Credentials"]));
        Grid.SetColumn(texts, 1);
        var signOut = Chip(s["Account_SignOut"], "account.signOut", () => _ = RunAsync(account.SignOutAsync));
        signOut.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(signOut, 2);
        signedInPanel.Children.Add(avatar);
        signedInPanel.Children.Add(texts);
        signedInPanel.Children.Add(signOut);

        busyRing = new ProgressRing { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 9, 0, 0), IsActive = false, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(busyRing, s["Account_Signing"]);
        busyRing.Loaded += (_, _) => busyRing.Foreground = ThemeBrushes.Get(busyRing, "AccentBrush");
        errorText = ErrorLine("account.error");

        Children.Add(signedOutPanel);
        Children.Add(codePanel);
        Children.Add(signedInPanel);
        Children.Add(busyRing);
        Children.Add(errorText);

        account.Changed += (_, _) => dispatcher.TryEnqueue(Render);
        ActualThemeChanged += (_, _) => Render();
        Loaded += (_, _) =>
        {
            // Mac: the Google row hides only when the config says Google is off (spec 07 section 4.3).
            if (!account.SignedIn)
            {
                _ = account.RefreshGoogleAvailabilityAsync();
            }
        };
        Render();
    }

    /// <summary>A neutral button with Google's "G", as Google's sign-in branding asks (Mac <c>GoogleButton</c>).</summary>
    internal static Button GoogleButton(string title, string automationId, Action click)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        label.Children.Add(new TextBlock { Text = "G", FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x42, 0x85, 0xF4)), VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Style = Style("ChipButtonStyle"), Content = label };
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetAutomationId(button, automationId);
        button.Click += (_, _) => click();
        return button;
    }

    // Port of: GoogleWaitingRow (Diduny/Features/Settings/GoogleAccountViews.swift)
    /// <summary>
    /// Shown while Google is open in the browser, for sign-in and for linking: a spinner, open the page again (Windows: the
    /// default browser; the Mac lists browsers), copy its link, Cancel.
    /// </summary>
    internal static SettingsRow GoogleWaitingRow(MainWindowServices services)
    {
        var s = services.Strings;
        var row = new SettingsRow { Title = s["Account_GoogleWaitingTitle"], Caption = s["Account_GoogleWaitingCaption"], Visibility = Visibility.Collapsed };
        var spinner = new ProgressRing { Width = 16, Height = 16, IsActive = false, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(spinner, s["Account_GoogleWaitingName"]);
        spinner.Loaded += (_, _) => spinner.Foreground = ThemeBrushes.Get(spinner, "AccentBrush");
        row.Controls.Add(spinner);
        // One split button keeps the row narrow (the Mac has one browser menu): open again, or copy the link from its menu.
        var copy = new MenuFlyoutItem { Text = s["Account_GoogleCopyLink"] };
        AutomationProperties.SetAutomationId(copy, "account.googleCopyLink");
        copy.Click += (_, _) =>
        {
            if (services.Account.GoogleAuthorizationUrl is { } url)
            {
                services.Clipboard.SetText(url.AbsoluteUri);
                Log.Ui.Info($"google link copied");
            }
        };
        var menu = new MenuFlyout();
        menu.Items.Add(copy);
        var reopen = new SplitButton { Content = s["Account_GoogleReopen"], Flyout = menu, CornerRadius = Res<CornerRadius>("SmallButtonRadius"), MinHeight = 26, FontSize = Res<double>("ContentFontSize") };
        AutomationProperties.SetName(reopen, s["Account_GoogleReopen"]);
        AutomationProperties.SetAutomationId(reopen, "account.googleReopen");
        reopen.Click += (_, _) => services.Account.ReopenGoogle();
        row.Controls.Add(reopen);
        row.Controls.Add(Chip(s["Account_Cancel"], "account.googleCancel", services.Account.CancelGoogle));
        AutomationProperties.SetAutomationId(row, "account.googleWaiting");
        return row;
    }

    /// <summary>Runs the spinner of a waiting row only while the row shows.</summary>
    internal static void SetWaitingSpinner(SettingsRow row, bool waiting)
    {
        if (row.Controls.Count > 0 && row.Controls[0] is ProgressRing ring)
        {
            ring.IsActive = waiting;
        }
    }

    /// <summary>The EN/UK text of a sign-in failure (the Mac <c>localizedDescription</c> of each error).</summary>
    internal static string ErrorText(Localizer s, AuthError error, string fallbackKey) => s[error switch
    {
        AuthError.GoogleUnavailable => "Account_ErrorGoogleUnavailable",
        AuthError.GoogleFailed => "Account_ErrorGoogleFailed",
        AuthError.GoogleCannotConfirm => "Account_ErrorGoogleCannotConfirm",
        AuthError.GoogleAccountTaken => "Account_ErrorGoogleTaken",
        AuthError.GoogleUnlinkFailed => "Account_ErrorGoogleUnlink",
        AuthError.TelegramSignInUnavailable => "Account_ErrorTelegramUnavailable",
        AuthError.TelegramOpenFailed => "Account_ErrorTelegramOpen",
        AuthError.MessengerWrongCode => "Account_ErrorTelegramWrongCode",
        AuthError.MessengerNotStarted => "Account_ErrorTelegramNotStarted",
        AuthError.MessengerExpired => "Account_ErrorTelegramExpired",
        AuthError.CodeCheckFailed => "Account_ErrorCodeCheck",
        AuthError.TooManyAttempts => "Account_ErrorTooMany",
        _ => fallbackKey,
    }];

    internal static TextBlock ErrorLine(string? automationId = null)
    {
        var line = Meta(string.Empty);
        line.Margin = new Thickness(0, 9, 0, 9);
        line.TextTrimming = TextTrimming.None;
        line.Visibility = Visibility.Collapsed;
        if (automationId is not null)
        {
            AutomationProperties.SetAutomationId(line, automationId);
        }

        AutomationProperties.SetLiveSetting(line, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        line.Loaded += (_, _) => line.Foreground = ThemeBrushes.Get(line, "NoBrush");
        line.ActualThemeChanged += (_, _) => line.Foreground = ThemeBrushes.Get(line, "NoBrush");
        return line;
    }

    internal static void SetError(TextBlock line, string? text)
    {
        line.Text = text ?? string.Empty;
        line.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Best effort (Mac <c>NSApp.activate</c>): Windows may only flash the taskbar button while the browser has focus.</summary>
    internal static void BringWindowToFront(UIElement element)
    {
        if (element.XamlRoot?.ContentIslandEnvironment?.AppWindowId is { } id && AppWindow.GetFromWindowId(id) is { } window)
        {
            window.Show(activateWindow: true);
        }
    }

    private static Button Chip(string text, string automationId, Action click)
    {
        var button = new Button { Content = text, Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(button, automationId);
        button.Click += (_, _) => click();
        return button;
    }

    private static StackPanel IconLabel(string glyph, string text)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        label.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, FontFamily = Res<FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return label;
    }

    /// <summary>The accent button in the Telegram blue (Mac <c>.tint</c>), white text in both themes.</summary>
    private static void TintTelegram(Button button)
    {
        var fill = new SolidColorBrush(TelegramBlue);
        var hover = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0x1C, 0x85, 0xC7));
        var pressed = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0x1C, 0x85, 0xC7));
        var text = new SolidColorBrush(Microsoft.UI.Colors.White);
        button.Resources["AccentButtonBackground"] = fill;
        button.Resources["AccentButtonBackgroundPointerOver"] = hover;
        button.Resources["AccentButtonBackgroundPressed"] = pressed;
        button.Resources["AccentButtonForeground"] = text;
        button.Resources["AccentButtonForegroundPointerOver"] = text;
        button.Resources["AccentButtonForegroundPressed"] = text;
        button.Resources["AccentButtonBorderBrush"] = fill;
        button.Resources["AccentButtonBorderBrushPointerOver"] = hover;
        button.Resources["AccentButtonBorderBrushPressed"] = pressed;
    }

    private static InputScope Scope(InputScopeNameValue value)
    {
        var scope = new InputScope();
        scope.Names.Add(new InputScopeName(value));
        return scope;
    }

    private static void OnEnter(KeyRoutedEventArgs e, Action action)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            action();
        }
    }

    /// <summary>Only an https://t.me link reaches here (AuthService checks it); it is never logged.</summary>
    private static void OpenTelegram(Uri url) => _ = Windows.System.Launcher.LaunchUriAsync(url);

    private void Render()
    {
        var signedIn = account.SignedIn;
        if (signedIn)
        {
            // A sign-in by email, Google or Telegram ends the others.
            pendingEmail = null;
            telegramLogin = null;
        }

        signedOutPanel.Visibility = !signedIn && pendingEmail is null ? Visibility.Visible : Visibility.Collapsed;
        codePanel.Visibility = !signedIn && pendingEmail is not null ? Visibility.Visible : Visibility.Collapsed;
        signedInPanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;

        telegramRow.Visibility = telegramLogin is null ? Visibility.Visible : Visibility.Collapsed;
        telegramCodeRow.Visibility = telegramLogin is null ? Visibility.Collapsed : Visibility.Visible;
        var waiting = account.IsWaitingForGoogle;
        googleWaitingRow.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        SetWaitingSpinner(googleWaitingRow, waiting);
        googleRow.Visibility = !waiting && account.GoogleAvailable ? Visibility.Visible : Visibility.Collapsed;

        if (pendingEmail is not null)
        {
            codeRow.Title = string.Format(culture, s["Account_CodeTitle"], pendingEmail);
        }

        RenderHeader();
        UpdateButtons();
    }

    // Port of: AccountSignInView signed-in HStack and AccountAvatar (GoogleAccountViews.swift)
    private void RenderHeader()
    {
        var google = account.Google;
        var email = account.Email;
        var name = string.IsNullOrEmpty(google?.Name) ? null : google.Name;
        nameText.Text = name ?? string.Empty;
        nameText.Visibility = name is null ? Visibility.Collapsed : Visibility.Visible;
        accountText.Text = !string.IsNullOrEmpty(email) ? email
            : account.TelegramUsername is { Length: > 0 } username ? "@" + username
            : s["Account_SignedInTelegram"];
        accountText.Style = Style(name is null ? "BodyTextStyle" : "MetaTextStyle");

        var initial = name ?? email;
        avatarLetter.Text = string.IsNullOrEmpty(initial) ? "?" : initial[..1].ToUpper(culture);

        var photo = google?.PictureUrl;
        if (photo != shownPhoto)
        {
            shownPhoto = photo;
            avatarPhoto.Fill = photo is not null && Uri.TryCreate(photo, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
                ? new ImageBrush { ImageSource = new BitmapImage(url) { DecodePixelWidth = 60 }, Stretch = Stretch.UniformToFill }
                : null;
        }

        avatarPhoto.Visibility = avatarPhoto.Fill is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateButtons()
    {
        sendCodeButton.IsEnabled = !busy && SignInInput.IsValidEmail(emailBox.Text.Trim());
        verifyButton.IsEnabled = !busy && SignInInput.IsCompleteCode(codeBox.Text);
        resendButton.IsEnabled = !busy;
        telegramButton.IsEnabled = !busy;
        googleButton.IsEnabled = !busy;
        busyRing.IsActive = busy;
        busyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(string? text) => SetError(errorText, text);

    private string ErrorFor(AccountCallResult result, string fallbackKey) => s[result switch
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

    private async Task StartTelegramAsync()
    {
        if (busy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var (login, error) = await account.StartTelegramSignInAsync();
            Log.Ui.Info($"telegram sign-in start ok={login is not null}");
            if (login is null)
            {
                ShowError(ErrorText(s, error ?? AuthError.TelegramOpenFailed, "Account_ErrorTelegramOpen"));
                return;
            }

            telegramLogin = login;
            telegramCodeBox.Text = string.Empty;
            OpenTelegram(login.Url);
        });
        if (telegramLogin is not null)
        {
            telegramCodeBox.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Only digits, at most six; the code is checked when the sixth digit is typed (as on the Mac).</summary>
    private void OnTelegramCodeChanged()
    {
        var normalized = SignInInput.NormalizeCode(telegramCodeBox.Text);
        if (normalized != telegramCodeBox.Text)
        {
            telegramCodeBox.Text = normalized;
            telegramCodeBox.SelectionStart = normalized.Length;
            return;
        }

        if (SignInInput.IsCompleteCode(normalized))
        {
            _ = VerifyTelegramAsync();
        }
    }

    private async Task VerifyTelegramAsync()
    {
        var code = telegramCodeBox.Text;
        if (busy || telegramLogin is not { } login || !SignInInput.IsCompleteCode(code))
        {
            return;
        }

        await RunAsync(async () =>
        {
            var error = await account.VerifyTelegramSignInAsync(login.LoginId, code);
            Log.Ui.Info($"telegram sign-in verify result={error?.ToString() ?? "ok"}");
            if (error is null)
            {
                telegramLogin = null;
                telegramCodeBox.Text = string.Empty;
                _ = account.RefreshUsageAsync();
                return;
            }

            ShowError(ErrorText(s, error.Value, "Account_ErrorCodeCheck"));
            telegramCodeBox.Text = string.Empty;
            if (error == AuthError.MessengerExpired)
            {
                // Start again: back to the Telegram button.
                telegramLogin = null;
            }
        });
    }

    private async Task SignInWithGoogleAsync()
    {
        ShowError(null);
        var error = await account.SignInWithGoogleAsync();
        Log.Ui.Info($"google sign-in result={error?.ToString() ?? "ok"}");
        if (error is null)
        {
            BringWindowToFront(this);
            _ = account.RefreshUsageAsync();
        }
        else if (error != AuthError.GoogleCancelled)
        {
            ShowError(ErrorText(s, error.Value, "Account_ErrorGoogleFailed"));
        }
    }

    private async Task SendCodeAsync()
    {
        var email = emailBox.Text.Trim();
        if (busy || !SignInInput.IsValidEmail(email))
        {
            ShowError(s["Account_ErrorInvalidEmail"]);
            return;
        }

        await RunAsync(async () =>
        {
            var result = await account.SendCodeAsync(email);
            Log.Ui.Info($"send code result={result}");
            if (result == AccountCallResult.Ok)
            {
                pendingEmail = email;
                codeBox.Text = string.Empty;
            }
            else
            {
                ShowError(ErrorFor(result, "Account_ErrorSend"));
            }
        });
        if (pendingEmail is not null)
        {
            codeBox.Focus(FocusState.Programmatic);
        }
    }

    private async Task VerifyAsync()
    {
        var code = codeBox.Text;
        if (busy || pendingEmail is not { } email || !SignInInput.IsCompleteCode(code))
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await account.VerifyCodeAsync(email, code);
            Log.Ui.Info($"verify code result={result}");
            if (result == AccountCallResult.Ok)
            {
                pendingEmail = null;
                emailBox.Text = string.Empty;
                codeBox.Text = string.Empty;
                _ = account.RefreshUsageAsync();
            }
            else
            {
                ShowError(ErrorFor(result, "Account_ErrorWrongCode"));
            }
        });
    }

    private async Task ResendAsync()
    {
        if (busy || pendingEmail is not { } email)
        {
            return;
        }

        await RunAsync(async () =>
        {
            codeBox.Text = string.Empty;
            var result = await account.SendCodeAsync(email);
            if (result != AccountCallResult.Ok)
            {
                ShowError(ErrorFor(result, "Account_ErrorResend"));
            }
        });
    }

    private void ChangeEmail()
    {
        pendingEmail = null;
        codeBox.Text = string.Empty;
        ShowError(null);
        Render();
        emailBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Only digits, at most six; the code is checked when the sixth digit is typed (as on the Mac).</summary>
    private void OnCodeChanged()
    {
        var normalized = SignInInput.NormalizeCode(codeBox.Text);
        if (normalized != codeBox.Text)
        {
            codeBox.Text = normalized;
            codeBox.SelectionStart = normalized.Length;
            return;
        }

        UpdateButtons();
        if (SignInInput.IsCompleteCode(normalized))
        {
            _ = VerifyAsync();
        }
    }
}
