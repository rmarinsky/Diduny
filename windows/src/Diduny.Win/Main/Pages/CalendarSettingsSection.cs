using System.Globalization;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// P7 A. Port of: CalendarSettingsSection, the Calendars group (Diduny/Features/Calendar/CalendarSettingsSection.swift),
/// on Microsoft Graph and Google accounts (spec 12 section 3.2): the "not set up" rows, the empty state with one Connect
/// button per configured provider, the consent sheet, one row per account, Refresh, "Add another account",
/// "Show agendas and people", error banners and the calendar picker. Every change is written at once.
/// </summary>
internal sealed class CalendarSettingsSection(CalendarComposition calendar, Localizer s, ITextClipboard clipboard, Func<XamlRoot?> xamlRoot, Func<ElementTheme> theme)
{
    private CalendarConnection Connection => calendar.Connection;

    /// <summary>Adds the Calendars group to <paramref name="column"/>.</summary>
    public void Build(StackPanel column, Func<bool> loading)
    {
        column.Children.Add(GroupHeading(s["Calendar_CalendarsGroup"], first: true));
        if (!calendar.Config.MicrosoftConfigured)
        {
            column.Children.Add(Plain(s["Calendar_MicrosoftNotSetUp"], "calendar.microsoftNotSetUp"));
        }

        if (!calendar.Config.GoogleConfigured)
        {
            column.Children.Add(Plain(s["Calendar_GoogleNotSetUp"], "calendar.googleNotSetUp"));
        }

        if (Banner() is { } banner)
        {
            column.Children.Add(banner);
        }

        if (calendar.IsConnecting)
        {
            column.Children.Add(WaitingRow());
        }

        var configuration = Connection.Configuration;
        if (!configuration.Connected || configuration.Accounts.Count == 0)
        {
            if (calendar.Config.AnyConfigured && !calendar.IsConnecting)
            {
                column.Children.Add(EmptyState());
            }

            return;
        }

        foreach (var account in configuration.Accounts)
        {
            column.Children.Add(AccountRow(account));
        }

        column.Children.Add(RefreshRow());
        if (!calendar.IsConnecting)
        {
            column.Children.Add(AddAccountRow());
        }

        var details = new SettingsRow { Title = s["Calendar_ShowAgendas"], ShowsHairline = false };
        var toggle = Switch(s["Calendar_ShowAgendas"], on => _ = Connection.SetEventDetailsAsync(on), loading);
        toggle.IsOn = configuration.EventDetails;
        AutomationProperties.SetAutomationId(toggle, "calendar.eventDetails");
        details.Controls.Add(toggle);
        column.Children.Add(details);
    }

    private static SettingsRow Plain(string text, string id)
    {
        var row = new SettingsRow { Title = text };
        AutomationProperties.SetAutomationId(row, id);
        return row;
    }

    private SettingsRow? Banner()
    {
        if (Connection.Problem is not { } problem)
        {
            return null;
        }

        var text = problem.Error switch
        {
            CalendarConnectionError.RestoreFailed => s["Calendar_ErrorRestore"],
            CalendarConnectionError.MeetingChanged => s["Calendar_ErrorMeetingChanged"],
            CalendarConnectionError.AdminConsentRequired => s["Calendar_ErrorAdminConsent"],
            CalendarConnectionError.SignInAgain => s.Format("Calendar_ErrorSignInAgain", AccountName(problem.Account)),
            _ => s["Calendar_ErrorRefresh"],
        };
        var row = new SettingsRow { Title = text };
        row.CaptionText.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(row, "calendar.problem");
        if (problem.Error == CalendarConnectionError.SignInAgain && problem.Account is { } account && Connection.IsProviderConfigured(account.Provider))
        {
            row.Controls.Add(Chip(s["Calendar_SignInAgain"], "calendar.signInAgain", () => _ = calendar.ConnectAsync(account.Provider)));
        }

        return row;
    }

    private string AccountName(CalendarAccount? account) => account switch
    {
        null => "Microsoft 365",
        { Provider: CalendarProvider.Microsoft } => s.Format("Calendar_AccountMicrosoft", account.Email),
        _ => s.Format("Calendar_AccountGoogle", account.Email),
    };

    /// <summary>"Connect calendars": the message and one button per configured provider (section 3.2).</summary>
    private StackPanel EmptyState()
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 8) };
        AutomationProperties.SetAutomationId(panel, "calendar.empty");
        panel.Children.Add(Body(s["Calendar_ConnectTitle"], strong: true));
        panel.Children.Add(Meta(s["Calendar_ConnectMessage"]));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        if (calendar.Config.MicrosoftConfigured)
        {
            buttons.Children.Add(Chip(s["Calendar_ConnectMicrosoft"], "calendar.connectMicrosoft", () => _ = ConnectWithConsentAsync(CalendarProvider.Microsoft)));
        }

        if (calendar.Config.GoogleConfigured)
        {
            buttons.Children.Add(Chip(s["Calendar_ConnectGoogle"], "calendar.connectGoogle", () => _ = ConnectWithConsentAsync(CalendarProvider.Google)));
        }

        panel.Children.Add(buttons);
        return panel;
    }

    private SettingsRow WaitingRow()
    {
        var row = new SettingsRow { Title = s["Calendar_WaitingForBrowser"] };
        AutomationProperties.SetAutomationId(row, "calendar.waiting");
        if (calendar.WaitingLink is { } link)
        {
            row.Caption = s["Calendar_PasteLinkHint"];
            row.Controls.Add(Chip(s["Calendar_CopyLink"], "calendar.copyLink", () => clipboard.SetText(link)));
        }

        row.Controls.Add(Chip(s["Calendar_Cancel"], "calendar.cancelConnect", calendar.CancelConnect));
        return row;
    }

    private SettingsRow AccountRow(CalendarAccount account)
    {
        var selected = Connection.Configuration.Selected.Count(id => CalendarIds.BelongsTo(account, id));
        var row = new SettingsRow
        {
            Title = AccountName(account),
            Caption = s.Format("Calendar_SelectedCount", selected.ToString(CultureInfo.CurrentCulture)),
        };
        AutomationProperties.SetAutomationId(row, "calendar.account");
        row.Controls.Add(Chip(s["Calendar_ManageCalendars"], "calendar.manage", () => _ = ShowPickerAsync()));
        return row;
    }

    private SettingsRow RefreshRow()
    {
        var caption = Connection.Busy
            ? s["Calendar_Refreshing"]
            : Connection.FetchedAt is { } read
                ? s.Format("Calendar_LastRead", read.ToLocalTime().ToString("t", CultureInfo.CurrentCulture))
                : null;
        var row = new SettingsRow { Title = s["Calendar_Refresh"], Caption = caption };
        var button = Chip(s["Calendar_Refresh"], "calendar.refresh", () => _ = Connection.RefreshAsync(force: true));
        button.IsEnabled = !Connection.Busy;
        row.Controls.Add(button);
        return row;
    }

    private SettingsRow AddAccountRow()
    {
        var row = new SettingsRow { Title = s["Calendar_AddAccount"] };
        if (calendar.Config.MicrosoftConfigured)
        {
            row.Controls.Add(Chip(s["Calendar_ConnectMicrosoft"], "calendar.addMicrosoft", () => _ = calendar.ConnectAsync(CalendarProvider.Microsoft)));
        }

        if (calendar.Config.GoogleConfigured)
        {
            row.Controls.Add(Chip(s["Calendar_ConnectGoogle"], "calendar.addGoogle", () => _ = calendar.ConnectAsync(CalendarProvider.Google)));
        }

        return row;
    }

    private static Button Chip(string text, string id, Action click)
    {
        var button = new Button { Content = text, Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The consent sheet (Mac width 540, Q59/Q63): three paragraphs, the checkbox, Connect on the left.</summary>
    private async Task ConnectWithConsentAsync(CalendarProvider provider)
    {
        if (xamlRoot() is not { } root)
        {
            return;
        }

        var content = new StackPanel { Spacing = 10, MaxWidth = 492 };
        foreach (var key in new[] { "Calendar_ConsentParagraph1", "Calendar_ConsentParagraph2", "Calendar_ConsentParagraph3" })
        {
            content.Children.Add(new TextBlock { Text = s[key], TextWrapping = TextWrapping.Wrap, Style = Style("BodyTextStyle") });
        }

        var allowed = new CheckBox { Content = new TextBlock { Text = s["Calendar_ConsentCheckbox"], TextWrapping = TextWrapping.Wrap } };
        AutomationProperties.SetAutomationId(allowed, "calendar.consentCheckbox");
        content.Children.Add(allowed);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = theme(),
            Title = s["Calendar_ConsentTitle"],
            Content = content,
            PrimaryButtonText = s["Calendar_Connect"],
            CloseButtonText = s["Calendar_Cancel"],
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        allowed.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = true;
        allowed.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = false;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await calendar.ConnectAsync(provider);
        }
    }

    /// <summary>
    /// "Choose calendars" (Mac 580×520): one group per account, suggested calendars first, then by title; checkbox,
    /// 9 epx color dot, title and detail; "Remove account" per group, "Disconnect calendars" and "Done".
    /// </summary>
    private async Task ShowPickerAsync()
    {
        if (xamlRoot() is not { } root)
        {
            return;
        }

        var list = new StackPanel { Spacing = 2 };
        var content = new StackPanel { Spacing = 8, Width = 532 };
        content.Children.Add(Meta(s["Calendar_PickerSubtitle"]));
        content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 340, VerticalScrollBarVisibility = Microsoft.UI.Xaml.Controls.ScrollBarVisibility.Auto });
        content.Children.Add(Meta(s["Calendar_PickerFooter"]));
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = theme(),
            Title = s["Calendar_PickerTitle"],
            Content = content,
            PrimaryButtonText = s["Calendar_Done"],
            SecondaryButtonText = s["Calendar_Disconnect"],
            DefaultButton = ContentDialogButton.Primary,
        };

        void Fill()
        {
            list.Children.Clear();
            foreach (var account in Connection.Configuration.Accounts)
            {
                var header = new Grid { Margin = new Thickness(0, 10, 0, 4) };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.Children.Add(Body(AccountName(account), strong: true));
                var remove = Chip(s["Calendar_RemoveAccount"], "calendar.removeAccount", () => _ = RemoveAsync(account));
                Grid.SetColumn(remove, 1);
                header.Children.Add(remove);
                list.Children.Add(header);
                var calendars = Connection.Calendars
                    .Where(c => c.Account.Provider == account.Provider && c.Account.AccountKey == account.AccountKey)
                    .OrderByDescending(CalendarSuggestion.Suggested)
                    .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase);
                foreach (var info in calendars)
                {
                    list.Children.Add(CalendarRow(info));
                }
            }
        }

        async Task RemoveAsync(CalendarAccount account)
        {
            await Connection.RemoveAccountAsync(account);
            if (Connection.Configuration.Accounts.Count == 0)
            {
                dialog.Hide();
                return;
            }

            Fill();
        }

        Fill();
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
        {
            await Connection.DisconnectAsync();
        }
    }

    private CheckBox CalendarRow(CalendarInfo info)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var color = info.ColorRgb is { } rgb
            ? Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)
            : Colors.Gray;
        label.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel();
        text.Children.Add(Body(info.Title));
        text.Children.Add(Meta(s[CalendarSuggestion.DetailKey(info)], wrap: false));
        label.Children.Add(text);
        var box = new CheckBox { Content = label, IsChecked = Connection.Configuration.Selected.Contains(info.CalendarId) };
        AutomationProperties.SetName(box, info.Title);
        box.Checked += (_, _) => Connection.SelectCalendar(info.CalendarId, true);
        box.Unchecked += (_, _) => Connection.SelectCalendar(info.CalendarId, false);
        return box;
    }
}
