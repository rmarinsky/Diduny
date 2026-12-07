using System.Globalization;
using Diduny.Win.Core.Billing;
using Diduny.Win.Core.Logging;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Account, Plan (feature account-billing, spec 07 section 9.2). Port of: BillingSettingsSection and BillingOfferView
/// (Diduny/Features/Settings/BillingSettingsSection.swift): subscription status and renewal, the Pro offer, the review
/// step and checkout in the system browser, "Check payment status", the policy link.
/// Windows v1 trims the offer: Pro monthly or annual from a segmented row; Support, Cloud and one-time annual are
/// reached only through a <c>diduny://billing</c> link. No four-card comparison, no local/cloud table, no supporter
/// community rows, no in-app policy sheet (the policy page opens in the browser). P6 S5 adds the "Add an email" row.
/// </summary>
public sealed partial class BillingSection : StackPanel
{
    private readonly MainWindowServices services;
    private readonly IBillingService billing;
    private readonly Localizer s;
    private readonly CultureInfo culture;
    private readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
    private BillingSelection chosen = new(BillingProduct.Pro, BillingInterval.Monthly, BillingPaymentMode.Recurring);
    private bool reviewing;
    private AddEmailRow? addEmailRow;

    public BillingSection(MainWindowServices services, IBillingService billing)
    {
        this.services = services;
        this.billing = billing;
        s = services.Strings;
        culture = CultureInfo.GetCultureInfo(s.Language);
        AutomationProperties.SetAutomationId(this, "account.billing");
        billing.Changed += (_, _) => dispatcher.TryEnqueue(Render);
        services.Account.Changed += (_, _) => dispatcher.TryEnqueue(OnAccountChanged);
        Loaded += (_, _) => _ = RefreshIfSignedInAsync();
        Render();
    }

    /// <summary>
    /// A <c>diduny://billing</c> link or the quota "Upgrade" button: opens the review of that offer (Mac
    /// <c>BillingOfferView.task(id: initialSelection)</c>). Payment still needs "Continue to WayForPay".
    /// </summary>
    public void ShowSelection(BillingSelection selection)
    {
        if (billing.State?.HasPendingCheckout != true)
        {
            chosen = selection;
            reviewing = true;
        }

        Render();
        _ = RefreshIfSignedInAsync();
    }

    private async Task RefreshIfSignedInAsync()
    {
        if (services.Account.SignedIn)
        {
            await billing.RefreshIfStaleAsync();
        }
    }

    private void OnAccountChanged()
    {
        if (!services.Account.SignedIn)
        {
            billing.Reset();
        }
        else
        {
            _ = billing.RefreshIfStaleAsync();
        }

        Render();
    }

    private void Render()
    {
        Children.Clear();
        Children.Add(GroupHeading(s["Billing_Plan"]));
        var signedIn = services.Account.SignedIn;
        if (signedIn && billing.State is { } state)
        {
            if (!state.HasPendingCheckout && state.IsPaid)
            {
                Subscription(state);
            }

            if (state.HasPendingCheckout)
            {
                Add(Row(s["Billing_ChangePlan"], null, ChipButton(s["Billing_ChangePlan"], ConfirmChangePlanAsync)));
            }

            if (state.Plan != "pro" || state.HasPendingCheckout)
            {
                Offer(state);
            }
        }
        else if (signedIn)
        {
            Add(Row(s[billing.IsLoading ? "Billing_Loading" : "Billing_CouldNotLoad"], null, Glyph("", "SecondaryTextBrush")));
        }
        else
        {
            Add(Row(s["Billing_Headline"], s["Billing_SignInCaption"]));
        }

        if (billing.NeedsEmail)
        {
            NeedsEmail();
        }

        if (billing.Failure is { } failure)
        {
            var error = Note(s[failure switch
            {
                BillingFailure.Unavailable => "Billing_ErrorUnavailable",
                BillingFailure.InvalidPaymentUrl => "Billing_ErrorInvalidUrl",
                BillingFailure.Network => "Billing_ErrorNetwork",
                _ => "Billing_ErrorFailed",
            }]);
            AutomationProperties.SetAutomationId(error, "billing.error");
            AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
            Add(error);
        }

        Add(Note(s["Billing_AlwaysFree"]));
        var terms = Row(s["Billing_Terms"], null, ChipButton(s["Billing_Terms"], () =>
        {
            Launch(BillingService.PublicPolicyUrl(s.Language == "uk-UA"));
            return Task.CompletedTask;
        }));
        terms.ShowsHairline = signedIn;
        Add(terms);
        if (signedIn)
        {
            var status = Row(s["Billing_CheckStatus"], null, ChipButton(s["Billing_CheckStatus"], CheckStatusAsync));
            status.ShowsHairline = false;
            Add(status);
        }
    }

    /// <summary>
    /// P6 S5 (spec 11 section 10.2), Mac BillingSettingsSection: checkout asked for an email. Without one, the Add an
    /// email row (kept across renders, so the typed address survives); once Account or this row adds it, say so.
    /// </summary>
    private void NeedsEmail()
    {
        if (services.AccountExtras is not { } extras)
        {
            Add(Note(s["Billing_NeedsEmail"]));
            return;
        }

        if (services.Account.Email is null)
        {
            addEmailRow ??= new AddEmailRow(s, extras, "Account_AddEmailPayReason", "billing");
            Add(addEmailRow);
            return;
        }

        var added = Note(s["Account_AddEmailAdded"]);
        added.Loaded += (_, _) => added.Foreground = ThemeBrushes.Get(added, "OkBrush");
        added.ActualThemeChanged += (_, _) => added.Foreground = ThemeBrushes.Get(added, "OkBrush");
        AutomationProperties.SetAutomationId(added, "billing.emailAdded");
        Add(added);
    }

    private void Subscription(BillingState state)
    {
        var pastDue = state.Status == "past_due";
        Add(Row(
            s[pastDue ? "Billing_PastDue" : state.Plan switch { "support" => "Billing_SupportActive", "cloud" => "Billing_CloudActive", _ => "Billing_ProActive" }],
            null,
            Glyph(pastDue ? "" : "", pastDue ? "WarnBrush" : "OkBrush")));
        if (pastDue)
        {
            Add(Row(s["Billing_ContactSupport"], s["Billing_PastDueCaption"], ChipButton(s["Billing_ContactSupport"], () =>
            {
                Launch(new Uri("mailto:newromka@gmail.com"));
                return Task.CompletedTask;
            })));
        }

        Add(Row(s["Billing_Billing"], null, Value(s[state.BillingInterval == BillingInterval.Yearly ? "Billing_Annual" : "Billing_Monthly"])));
        if (BillingState.DisplayDate(state.ActiveUntil, culture) is { } until)
        {
            Add(Row(s[pastDue ? "Billing_LastPeriodEnded" : "Billing_AccessUntil"], null, Value(until)));
        }

        if (state.PaymentMode == BillingPaymentMode.OneTime)
        {
            Add(Note(s["Billing_OneTimeNote"]));
        }
        else if (state.CancelAtPeriodEnd)
        {
            Add(Row(s["Billing_Resume"], s["Billing_ResumeCaption"], ChipButton(s["Billing_Resume"], async () =>
            {
                if (await billing.SetRenewalAsync(true) is { } url)
                {
                    Launch(url);
                    await billing.RefreshAsync();
                }
            })));
        }
        else
        {
            if (BillingState.DisplayDate(state.RenewsAt, culture) is { } next)
            {
                Add(Row(s["Billing_NextPayment"], null, Value(next)));
            }

            Add(Row(s["Billing_CancelRenewal"], null, ChipButton(s["Billing_CancelRenewal"], ConfirmCancelRenewalAsync)));
        }
    }

    private void Offer(BillingState state)
    {
        var pending = state.HasPendingCheckout;
        Add(Row(
            s[pending ? "Billing_FinishPayment" : reviewing ? "Billing_Review" : "Billing_Headline"],
            s[pending ? "Billing_FinishCaption" : "Billing_OfferCaption"]));

        if (!pending && !reviewing)
        {
            if (!state.IsPaid)
            {
                Add(Row(s["Billing_Benefit1"], s["Billing_Benefit1Caption"], Glyph("", "SecondaryTextBrush")));
                Add(Row(s["Billing_Benefit2"], s["Billing_Benefit2Caption"], Glyph("", "SecondaryTextBrush")));
                Add(Row(s["Billing_Benefit3"], s["Billing_Benefit3Caption"], Glyph("", "SecondaryTextBrush")));
            }

            var period = new SegmentedControl();
            period.SetItems(s["Billing_PaymentPeriod"], [s["Billing_Monthly"], s["Billing_Annual"]]);
            period.SelectedIndex = chosen.Interval == BillingInterval.Yearly ? 1 : 0;
            period.SelectionChanged += index =>
            {
                chosen = chosen with { Interval = index == 1 ? BillingInterval.Yearly : BillingInterval.Monthly };
                Render();
            };
            Add(Row(s["Billing_Billing"], state.HasTwoMonthsFree && chosen.Interval == BillingInterval.Yearly ? s["Billing_TwoMonthsFree"] : null, period));

            var pro = state.Plans.FirstOrDefault(p => p.BillingInterval == chosen.Interval);
            var price = pro?.FormattedPrice(culture) ?? "—";
            var choose = AccentButton(s["Billing_ChoosePro"], () =>
            {
                chosen = new BillingSelection(BillingProduct.Pro, chosen.Interval, BillingPaymentMode.Recurring);
                reviewing = true;
                Render();
                return Task.CompletedTask;
            });
            choose.IsEnabled = pro is not null && !billing.IsLoading;
            AutomationProperties.SetAutomationId(choose, "billing.choosePro");
            Add(Row(s["Billing_ProName"], string.Format(culture, s[chosen.Interval == BillingInterval.Yearly ? "Billing_ProYearly" : "Billing_ProMonthly"], price), choose));
            return;
        }

        var selection = state.PurchaseSelection(chosen);
        if (state.PlanFor(selection) is not { } plan)
        {
            Add(Note(s["Billing_PricesUnavailable"]));
            return;
        }

        Add(Row(s["Billing_PlanRow"], null, Value(s[selection.Product switch
        {
            BillingProduct.Support => "Billing_SupportName",
            BillingProduct.Cloud => "Billing_CloudName",
            _ => "Billing_ProName",
        }])));
        Add(Row(s["Billing_PaymentPeriod"], null, Value(s[selection.Interval == BillingInterval.Yearly ? "Billing_12Months" : "Billing_1Month"])));
        if (!pending || state.PendingPlan is not null)
        {
            Add(Row(s["Billing_Total"], null, Value(plan.FormattedPrice(culture))));
        }

        if (pending && state.PendingPlan is null)
        {
            Add(Note(s["Billing_PendingNote"]));
        }
        else if (selection.PaymentMode == BillingPaymentMode.OneTime)
        {
            Add(Note(string.Format(culture, s["Billing_OneTimeTerms"], plan.FormattedPrice(culture))));
        }
        else
        {
            Add(Note(string.Format(
                culture,
                s["Billing_RecurringTerms"],
                plan.FormattedPrice(culture),
                s[selection.Interval == BillingInterval.Yearly ? "Billing_OnceAYear" : "Billing_EachMonth"])));
        }

        if (reviewing && !pending)
        {
            Add(Note(s["Billing_AcceptNote"]));
        }

        if (!billing.CheckoutAvailable)
        {
            Add(Note(s["Billing_Unavailable"]));
            return;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 9, 0, 9) };
        var pay = AccentButton(s["Billing_ContinueToPay"], () => CheckoutAsync(selection));
        pay.IsEnabled = !billing.IsLoading;
        AutomationProperties.SetAutomationId(pay, "billing.continue");
        buttons.Children.Add(pay);
        if (reviewing && !pending)
        {
            buttons.Children.Add(ChipButton(s["Billing_BackToPlans"], () =>
            {
                reviewing = false;
                Render();
                return Task.CompletedTask;
            }));
        }

        Add(buttons);
    }

    private async Task CheckoutAsync(BillingSelection selection)
    {
        if (await billing.CheckoutAsync(selection) is { } url)
        {
            Launch(url);
            await billing.RefreshAsync();
        }
    }

    /// <summary>Mac: sync with the payment provider when checkout is on, then the usage.</summary>
    private async Task CheckStatusAsync()
    {
        await billing.RefreshAsync(sync: billing.CheckoutAvailable);
        await services.Account.RefreshUsageAsync();
    }

    private async Task ConfirmChangePlanAsync()
    {
        if (await ConfirmAsync(s["Billing_ChangePlanTitle"], s["Billing_ChangePlanText"], s["Billing_ChangePlan"]) && await billing.AbandonCheckoutAsync())
        {
            reviewing = false;
            Render();
        }
    }

    private async Task ConfirmCancelRenewalAsync()
    {
        if (await ConfirmAsync(s["Billing_CancelRenewalTitle"], s["Billing_CancelRenewalText"], s["Billing_CancelRenewalButton"]))
        {
            await billing.SetRenewalAsync(false);
        }
    }

    private async Task<bool> ConfirmAsync(string title, string text, string primary)
    {
        // Spec 05 section 6.3: primary on the left, Cancel on the right; destructive actions default to Cancel.
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            CloseButtonText = s["Dialog_Cancel"],
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static void Launch(Uri url)
    {
        // The payment URL was checked against the proxy host (spec 07 section 9.2); it is never logged.
        _ = Windows.System.Launcher.LaunchUriAsync(url);
        Log.Ui.Info($"billing opened browser");
    }

    private void Add(UIElement element) => Children.Add(element);

    private static SettingsRow Row(string title, string? caption, UIElement? control = null)
    {
        var row = new SettingsRow { Title = title, Caption = caption };
        if (control is not null)
        {
            row.Controls.Add(control);
        }

        return row;
    }

    private static TextBlock Note(string text)
    {
        var note = Meta(text);
        note.Margin = new Thickness(0, 9, 0, 9);
        note.TextTrimming = TextTrimming.None;
        return note;
    }

    private static TextBlock Value(string text)
    {
        var value = Body(text);
        value.Loaded += (_, _) => value.Foreground = ThemeBrushes.Get(value, "SecondaryTextBrush");
        value.ActualThemeChanged += (_, _) => value.Foreground = ThemeBrushes.Get(value, "SecondaryTextBrush");
        return value;
    }

    private static FontIcon Glyph(string glyph, string brush)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 14, FontFamily = Res<FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center };
        icon.Loaded += (_, _) => icon.Foreground = ThemeBrushes.Get(icon, brush);
        icon.ActualThemeChanged += (_, _) => icon.Foreground = ThemeBrushes.Get(icon, brush);
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return icon;
    }

    private Button ChipButton(string text, Func<Task> action) => MakeButton(text, "ChipButtonStyle", action);

    private Button AccentButton(string text, Func<Task> action) => MakeButton(text, "BrandAccentButtonStyle", action);

    private Button MakeButton(string text, string style, Func<Task> action)
    {
        var button = new Button { Content = text, Style = Style(style), IsEnabled = !billing.IsLoading };
        button.Click += async (_, _) => await action();
        return button;
    }
}
