using Diduny.Win.Core.Billing;

namespace Diduny.Win.Core.Tests.Billing;

/// <summary>Port of: BillingServiceTests.websiteSelection (DidunyTests/BillingServiceTests.swift), plus the URL checks.</summary>
public sealed class BillingSelectionTests
{
    [Fact]
    public void Website_billing_links_preserve_supported_plans_and_reject_invalid_purchases()
    {
        var support = BillingSelection.Parse("diduny://billing?product=support&interval=monthly");
        Assert.Equal(BillingProduct.Support, support?.Product);
        Assert.Equal(BillingInterval.Monthly, support?.Interval);
        Assert.Null(BillingSelection.Parse("diduny://billing?product=support&interval=yearly"));
        Assert.Null(BillingSelection.Parse("diduny://billing?product=lifetime&interval=yearly"));
        Assert.Null(BillingSelection.Parse("https://billing?product=pro&interval=yearly"));
        var annual = BillingSelection.Parse("diduny://billing?product=pro&interval=yearly&mode=one_time");
        Assert.Equal(BillingPaymentMode.OneTime, annual?.PaymentMode);
    }

    [Fact]
    public void Defaults_are_pro_monthly_recurring() =>
        Assert.Equal(
            new BillingSelection(BillingProduct.Pro, BillingInterval.Monthly, BillingPaymentMode.Recurring),
            BillingSelection.Parse("diduny://billing"));

    [Theory]
    [InlineData("diduny://billing/pay")]
    [InlineData("diduny://user@billing")]
    [InlineData("diduny://user:pw@billing")]
    [InlineData("diduny://billing:443")]
    [InlineData("diduny://billing?product=pro&product=support")]
    [InlineData("diduny://account")]
    [InlineData("diduny://billing?product=")]
    [InlineData("diduny://billing?mode=one_time")]
    [InlineData("DIDUNY://billing")]
    [InlineData(null)]
    public void Links_with_extra_parts_are_rejected(string? url) => Assert.Null(BillingSelection.Parse(url));

    [Fact]
    public void The_slash_Windows_adds_after_the_host_is_accepted() =>
        Assert.Equal(BillingInterval.Yearly, BillingSelection.Parse("diduny://billing/?product=pro&interval=yearly")?.Interval);

    [Fact]
    public void Fragment_is_ignored_and_values_are_percent_decoded() =>
        Assert.Equal(BillingInterval.Yearly, BillingSelection.Parse("diduny://billing?interval=%79early#top")?.Interval);

    [Fact]
    public void Find_returns_the_link_among_launch_arguments()
    {
        Assert.Equal("diduny://billing", DeepLink.Find(["--background", "diduny://billing"]));
        Assert.Null(DeepLink.Find(["--background"]));
    }
}
