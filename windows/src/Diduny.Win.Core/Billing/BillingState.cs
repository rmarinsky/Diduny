using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Billing;

/// <summary>The proxy writes the billing enums in snake case: "monthly", "one_time", "pro".</summary>
public sealed class SnakeCaseEnumConverter<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false)
    where T : struct, Enum;

// Port of: BillingPlan (Diduny/Core/Services/BillingService.swift). Spec 07 section 9.2.
public sealed record BillingPlan
{
    public required BillingInterval BillingInterval { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public required string ProductName { get; init; }

    public BillingPaymentMode? PaymentMode { get; init; }

    public BillingProduct? Product { get; init; }

    /// <summary>Mac <c>amount.formatted(.currency(code:))</c>: the amount with the currency sign in the UI culture.</summary>
    public string FormattedPrice(CultureInfo culture) => FormatAmount(Amount, Currency, culture);

    public static string FormatAmount(decimal amount, string currency, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var format = (NumberFormatInfo)culture.NumberFormat.Clone();
        format.CurrencySymbol = currency switch
        {
            "USD" => "$",
            "EUR" => "€",
            "UAH" => "₴",
            _ => currency,
        };
        return amount.ToString("C2", format);
    }
}

// Port of: BillingCommunity (Diduny/Core/Services/BillingService.swift).
public sealed record BillingCommunity
{
    public required bool Eligible { get; init; }

    public string? Url { get; init; }
}

// Port of: BillingState (Diduny/Core/Services/BillingService.swift). The answer of billing/me, sync, abandon, cancel, resume.
public sealed record BillingState
{
    public required string Plan { get; init; }

    public required string Status { get; init; }

    public BillingInterval? BillingInterval { get; init; }

    public string? ActiveUntil { get; init; }

    public string? RenewsAt { get; init; }

    public required bool CancelAtPeriodEnd { get; init; }

    public required IReadOnlyList<BillingPlan> Plans { get; init; }

    public string? PendingOrderReference { get; init; }

    public BillingInterval? PendingBillingInterval { get; init; }

    public bool? CheckoutAvailable { get; init; }

    public BillingPlan? PendingPlan { get; init; }

    public BillingPaymentMode? PaymentMode { get; init; }

    public BillingPlan? OneTimeAnnualPlan { get; init; }

    public BillingPlan? SupportPlan { get; init; }

    public BillingPlan? CloudPlan { get; init; }

    public BillingCommunity? Community { get; init; }

    /// <summary>A paid plan (Mac <c>BillingSettingsSection.isPaid</c>).</summary>
    public bool IsPaid => IsPaidPlan(Plan);

    public bool HasPendingCheckout => PendingOrderReference is not null;

    public bool HasTwoMonthsFree
    {
        get
        {
            var monthly = Plans.FirstOrDefault(p => p.BillingInterval == Billing.BillingInterval.Monthly);
            var annual = Plans.FirstOrDefault(p => p.BillingInterval == Billing.BillingInterval.Yearly);
            return monthly is not null && annual is not null && monthly.Amount > 0 && monthly.Currency == annual.Currency
                && annual.Amount == monthly.Amount * 10;
        }
    }

    public static bool IsPaidPlan(string? plan) => plan is "support" or "cloud" or "pro";

    /// <summary>
    /// Port of: BillingOfferNavigation.selectedPlan / purchaseSelection: the pending checkout's plan, else the plan for
    /// the chosen offer (Support and Cloud are monthly only).
    /// </summary>
    public BillingPlan? PlanFor(BillingSelection selection)
    {
        if (PendingPlan is not null && HasPendingCheckout)
        {
            return PendingPlan;
        }

        return selection.Product switch
        {
            BillingProduct.Support => SupportPlan,
            BillingProduct.Cloud => CloudPlan,
            _ when selection.PaymentMode == BillingPaymentMode.OneTime => OneTimeAnnualPlan,
            _ => Plans.FirstOrDefault(p => p.BillingInterval == selection.Interval),
        };
    }

    /// <summary>Port of: BillingOfferNavigation.purchaseSelection: a pending checkout keeps its own offer.</summary>
    public BillingSelection PurchaseSelection(BillingSelection chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        if (HasPendingCheckout)
        {
            return new BillingSelection(
                PendingPlan?.Product ?? BillingProduct.Pro,
                PendingPlan?.BillingInterval ?? PendingBillingInterval ?? chosen.Interval,
                PendingPlan?.PaymentMode ?? BillingPaymentMode.Recurring);
        }

        return chosen.Product == BillingProduct.Pro
            ? chosen
            : chosen with { Interval = Billing.BillingInterval.Monthly, PaymentMode = BillingPaymentMode.Recurring };
    }

    /// <summary>An ISO 8601 date of the state (activeUntil, renewsAt) as a short date, or null.</summary>
    public static string? DisplayDate(string? value, CultureInfo culture) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date.ToLocalTime().ToString("d MMM yyyy", culture)
            : null;
}

/// <summary>The answer of billing/checkout and billing/resume.</summary>
public sealed record BillingCheckout
{
    public required string PaymentUrl { get; init; }
}
