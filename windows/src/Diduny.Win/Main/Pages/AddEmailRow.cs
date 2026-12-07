using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Session;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using static Diduny.Win.Main.Pages.SettingsLayout;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages;

// Port of: AddEmailRow (Diduny/Features/Settings/AddEmailRow.swift)
/// <summary>
/// P6 S5 (spec 11 section 10.2): adds an email to an account made through Telegram: an address, then the code sent to
/// it, checked when the sixth digit is typed. Used in Sign-in methods and in the Plan group. Never logs the email or code.
/// </summary>
public sealed partial class AddEmailRow : StackPanel
{
    private readonly IAccountExtrasSource source;
    private readonly Localizer s;
    private readonly CultureInfo culture;
    private readonly Action onAdded;
    private readonly SettingsRow emailRow;
    private readonly SettingsRow codeRow;
    private readonly TextBox emailBox;
    private readonly TextBox codeBox;
    private readonly Button sendButton;
    private readonly Button resendButton;
    private readonly ProgressRing spinner;
    private readonly TextBlock error;
    private string email = string.Empty;
    private bool codeSent;
    private bool working;

    /// <param name="reasonKey">Why the email is asked for, shown under the field.</param>
    /// <param name="identifierPrefix">Keeps automation ids unique when two rows share a screen ("account", "billing").</param>
    public AddEmailRow(Localizer strings, IAccountExtrasSource source, string reasonKey, string identifierPrefix, Action? onAdded = null)
    {
        this.source = source;
        s = strings;
        culture = CultureInfo.GetCultureInfo(s.Language);
        this.onAdded = onAdded ?? (() => { });

        emailBox = new TextBox { Width = 200, PlaceholderText = s["Account_EmailPlaceholder"], InputScope = Scope(InputScopeNameValue.EmailSmtpAddress) };
        AutomationProperties.SetName(emailBox, s["Account_EmailName"]);
        AutomationProperties.SetAutomationId(emailBox, $"{identifierPrefix}.addEmail");
        emailBox.TextChanged += (_, _) => Update();
        emailBox.KeyDown += OnEmailKeyDown;
        sendButton = new Button { Content = s["Account_SendCode"], Style = Style("BrandAccentButtonStyle") };
        AutomationProperties.SetAutomationId(sendButton, $"{identifierPrefix}.addEmailSend");
        sendButton.Click += (_, _) => _ = SendAsync();
        emailRow = new SettingsRow { Title = s["Account_AddEmail"], Caption = s[reasonKey] };
        emailRow.Controls.Add(emailBox);
        emailRow.Controls.Add(sendButton);

        codeBox = new TextBox { Width = 140, PlaceholderText = s["Account_AddEmailCodePlaceholder"], InputScope = Scope(InputScopeNameValue.Number), MaxLength = 12 };
        AutomationProperties.SetName(codeBox, s["Account_AddEmailCodeName"]);
        AutomationProperties.SetAutomationId(codeBox, $"{identifierPrefix}.addEmailCode");
        codeBox.TextChanged += OnCodeChanged;
        resendButton = new Button { Content = s["Account_ResendCode"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(resendButton, $"{identifierPrefix}.addEmailResend");
        resendButton.Click += (_, _) => _ = SendAsync();
        var change = new Button { Content = s["Account_ChangeEmail"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(change, $"{identifierPrefix}.addEmailChange");
        change.Click += (_, _) =>
        {
            codeSent = false;
            codeBox.Text = string.Empty;
            ShowError(null);
            Update();
            emailBox.Focus(FocusState.Programmatic);
        };
        codeRow = new SettingsRow { Caption = s["Account_AddEmailCodeCaption"] };
        codeRow.Controls.Add(codeBox);
        codeRow.Controls.Add(resendButton);
        codeRow.Controls.Add(change);

        spinner = new ProgressRing { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 9, 0, 9), IsActive = false };
        error = Meta(string.Empty);
        error.Margin = new Thickness(0, 9, 0, 9);
        error.TextTrimming = TextTrimming.None;
        AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        error.Loaded += (_, _) => error.Foreground = ThemeBrushes.Get(error, "NoBrush");
        error.ActualThemeChanged += (_, _) => error.Foreground = ThemeBrushes.Get(error, "NoBrush");

        Children.Add(emailRow);
        Children.Add(codeRow);
        Children.Add(spinner);
        Children.Add(error);
        ShowError(null);
        Update();
    }

    /// <summary>The text for an add-email failure (Mac AuthService.checkAddEmail).</summary>
    public static string ErrorKey(AuthError error) => error switch
    {
        AuthError.EmailTaken => "Account_AddEmailErrorTaken",
        AuthError.EmailAlreadySet => "Account_AddEmailErrorAlreadySet",
        AuthError.TooManyAttempts => "Account_ErrorTooMany",
        AuthError.WrongOrExpiredCode or AuthError.InvalidOtp => "Account_AddEmailErrorWrongCode",
        AuthError.InvalidEmail => "Account_ErrorInvalidEmail",
        _ => "Account_AddEmailErrorFailed",
    };

    private static InputScope Scope(InputScopeNameValue name)
    {
        var scope = new InputScope();
        scope.Names.Add(new InputScopeName(name));
        return scope;
    }

    private void Update()
    {
        emailRow.Visibility = codeSent ? Visibility.Collapsed : Visibility.Visible;
        codeRow.Visibility = codeSent ? Visibility.Visible : Visibility.Collapsed;
        codeRow.Title = string.Format(culture, s["Account_CodeTitle"], email);
        sendButton.IsEnabled = !working && SignInInput.IsValidEmail(emailBox.Text.Trim());
        resendButton.IsEnabled = !working;
        codeBox.IsReadOnly = working;
        spinner.IsActive = working;
        spinner.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(spinner, s[codeSent ? "Account_AddEmailChecking" : "Account_AddEmailSending"]);
    }

    private void ShowError(string? text)
    {
        error.Text = text ?? string.Empty;
        error.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task SendAsync()
    {
        var typed = emailBox.Text.Trim();
        if (working || !SignInInput.IsValidEmail(typed))
        {
            return;
        }

        email = typed;
        var failure = await RunAsync(() => source.SendEmailLinkCodeAsync(typed));
        if (failure is null)
        {
            codeSent = true;
            Update();
            codeBox.Focus(FocusState.Programmatic);
        }
    }

    private async Task VerifyAsync()
    {
        var code = codeBox.Text;
        if (working || !SignInInput.IsCompleteCode(code))
        {
            return;
        }

        var failure = await RunAsync(() => source.VerifyEmailLinkAsync(email, code));
        if (failure is null)
        {
            codeSent = false;
            emailBox.Text = string.Empty;
            codeBox.Text = string.Empty;
            Update();
            onAdded();
        }
        else
        {
            codeBox.Text = string.Empty;
        }
    }

    private async Task<AuthError?> RunAsync(Func<Task<AuthError?>> call)
    {
        working = true;
        ShowError(null);
        Update();
        AuthError? failure;
        try
        {
            failure = await call();
        }
        finally
        {
            working = false;
            Update();
        }

        if (failure is { } kind)
        {
            Log.Ui.Info($"add email failed kind={kind}");
            ShowError(s[ErrorKey(kind)]);
        }

        return failure;
    }

    private void OnEmailKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = SendAsync();
        }
    }

    /// <summary>Only digits, at most six; the code is checked when the sixth digit is typed (Mac onChange(of: code)).</summary>
    private void OnCodeChanged(object sender, TextChangedEventArgs e)
    {
        var normalized = SignInInput.NormalizeCode(codeBox.Text);
        if (normalized != codeBox.Text)
        {
            codeBox.Text = normalized;
            codeBox.SelectionStart = normalized.Length;
            return;
        }

        if (SignInInput.IsCompleteCode(normalized))
        {
            _ = VerifyAsync();
        }
    }
}
