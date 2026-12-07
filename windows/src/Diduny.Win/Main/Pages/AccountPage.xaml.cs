using System.Globalization;
using Diduny.Win.Core.Logging;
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
/// Account (spec 05 section 5): the shared sign-in rows (<see cref="SignInView"/>: Telegram, Google, email code, the
/// signed-in header), cloud usage (used / limit hours, Refresh), and the proxy URL field in dev and test builds. P4 adds
/// Plan; P6 S5 adds Sign-in methods (Add an email, Google link), Telegram and Notifications (<see cref="AccountExtrasView"/>).
/// Privacy and local usage come later.
/// </summary>
public sealed partial class AccountPage : UserControl
{
    private readonly MainWindowServices services;
    private readonly DispatcherQueue dispatcher;
    private readonly CultureInfo culture;
    private readonly BillingSection? billingSection;
    private readonly AccountExtrasView? extrasView;
    private bool refreshing;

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

        SignInHost.Content = new SignInView(services);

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

    /// <summary>
    /// P6 S5: the main window was activated while Account is on screen (Q42: no timer). Reads the Telegram link again,
    /// so a link made in Telegram shows without reopening the page.
    /// </summary>
    public void OnWindowActivated()
    {
        if (IsLoaded)
        {
            extrasView?.Refresh();
        }
    }

    private void Render()
    {
        UsageGroup.Visibility = services.Account.SignedIn ? Visibility.Visible : Visibility.Collapsed;
        RenderUsage();
        RefreshButton.IsEnabled = !refreshing;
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

    private void OnUpgrade(object sender, RoutedEventArgs e) =>
        ShowBilling(new Core.Billing.BillingSelection(Core.Billing.BillingProduct.Pro, Core.Billing.BillingInterval.Monthly, Core.Billing.BillingPaymentMode.Recurring));

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (refreshing)
        {
            return;
        }

        refreshing = true;
        Render();
        try
        {
            await services.Account.RefreshUsageAsync();
        }
        finally
        {
            refreshing = false;
            Render();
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
