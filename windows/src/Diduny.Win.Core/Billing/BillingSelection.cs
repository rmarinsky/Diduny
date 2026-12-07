using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Billing;

// Port of: BillingProduct, BillingInterval, BillingPaymentMode (Diduny/Core/Services/BillingService.swift)
[JsonConverter(typeof(SnakeCaseEnumConverter<BillingProduct>))]
public enum BillingProduct
{
    Pro,
    Support,
    Cloud,
}

[JsonConverter(typeof(SnakeCaseEnumConverter<BillingInterval>))]
public enum BillingInterval
{
    Monthly,
    Yearly,
}

[JsonConverter(typeof(SnakeCaseEnumConverter<BillingPaymentMode>))]
public enum BillingPaymentMode
{
    Recurring,
    OneTime,
}

/// <summary>
/// Port of: BillingSelection (Diduny/Core/Services/BillingService.swift). An external <c>diduny://billing</c> link
/// selects an offer only. Authentication, server pricing and payment confirmation remain required.
/// </summary>
public sealed record BillingSelection(BillingProduct Product, BillingInterval Interval, BillingPaymentMode PaymentMode)
{
    public const string Scheme = "diduny";

    /// <summary>Returns null for anything but a valid <c>diduny://billing?product=&amp;interval=&amp;mode=</c> link.</summary>
    public static BillingSelection? Parse(string? url)
    {
        if (!DeepLink.TrySplit(url, out var host, out var path, out var query) || host != "billing" || path.Length != 0)
        {
            return null;
        }

        var items = DeepLink.QueryItems(query);
        if (items is null || items.Select(i => i.Name).Distinct(StringComparer.Ordinal).Count() != items.Count)
        {
            return null;
        }

        string? Value(string name) => items.FirstOrDefault(i => i.Name == name).Value;

        BillingProduct? product = (Value("product") ?? "pro") switch
        {
            "pro" => BillingProduct.Pro,
            "support" => BillingProduct.Support,
            "cloud" => BillingProduct.Cloud,
            _ => null,
        };
        BillingInterval? interval = (Value("interval") ?? "monthly") switch
        {
            "monthly" => BillingInterval.Monthly,
            "yearly" => BillingInterval.Yearly,
            _ => null,
        };
        BillingPaymentMode? mode = (Value("mode") ?? "recurring") switch
        {
            "recurring" => BillingPaymentMode.Recurring,
            "one_time" => BillingPaymentMode.OneTime,
            _ => null,
        };
        if (product is not { } p || interval is not { } i || mode is not { } m)
        {
            return null;
        }

        if (!(p == BillingProduct.Pro || (i == BillingInterval.Monthly && m == BillingPaymentMode.Recurring)))
        {
            return null;
        }

        if (m == BillingPaymentMode.OneTime && i != BillingInterval.Yearly)
        {
            return null;
        }

        return new BillingSelection(p, i, m);
    }
}

/// <summary>Splits a <c>diduny://</c> link the way Foundation's URL does for the checks BillingSelection makes.</summary>
public static class DeepLink
{
    /// <summary>The first launch argument that is a diduny:// link, if any.</summary>
    public static string? Find(IEnumerable<string> args) =>
        args.FirstOrDefault(a => a.StartsWith(BillingSelection.Scheme + "://", StringComparison.Ordinal));

    /// <summary>
    /// Scheme must be exactly <c>diduny</c>. The authority must be a bare host: a user, password or port makes the
    /// link invalid (BillingSelection rejects them). The fragment is ignored.
    /// </summary>
    public static bool TrySplit(string? url, out string host, out string path, out string? query)
    {
        host = path = string.Empty;
        query = null;
        const string prefix = BillingSelection.Scheme + "://";
        if (url is null || !url.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = url[prefix.Length..];
        var hash = rest.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            rest = rest[..hash];
        }

        var q = rest.IndexOf('?', StringComparison.Ordinal);
        if (q >= 0)
        {
            query = rest[(q + 1)..];
            rest = rest[..q];
        }

        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        host = slash >= 0 ? rest[..slash] : rest;
        path = slash >= 0 ? rest[slash..] : string.Empty;
        // Windows deviation: ShellExecute canonicalizes "diduny://billing?x" to "diduny://billing/?x" before it
        // starts the app, so a lone "/" counts as no path. "diduny://billing/pay" is still rejected.
        if (path == "/")
        {
            path = string.Empty;
        }

        return host.Length > 0 && host.IndexOfAny(['@', ':']) < 0;
    }

    /// <summary>URLComponents.queryItems: null for a link that does not decode; a name without '=' has a null value.</summary>
    public static IReadOnlyList<(string Name, string? Value)>? QueryItems(string? query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return [];
        }

        var items = new List<(string, string?)>();
        foreach (var part in query.Split('&'))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            try
            {
                var name = Uri.UnescapeDataString(eq >= 0 ? part[..eq] : part);
                var value = eq >= 0 ? Uri.UnescapeDataString(part[(eq + 1)..]) : null;
                items.Add((name, value));
            }
            catch (UriFormatException)
            {
                return null;
            }
        }

        return items;
    }
}
