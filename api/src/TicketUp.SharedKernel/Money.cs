using System.Globalization;

namespace TicketUp.SharedKernel;

/// <summary>
/// Amounts are whole numbers in a currency's smallest unit, so there is no rounding drift.
/// UGX and XOF have no cents, so 5000 means UGX 5,000. KES and USD have cents, so 5000 means 50.00.
/// </summary>
public static class Money
{
    public const string DefaultCurrency = "UGX";

    private static readonly Dictionary<string, int> Decimals = new() { ["UGX"] = 0, ["KES"] = 2, ["USD"] = 2, ["XOF"] = 0 };

    public static IReadOnlyCollection<string> Currencies => Decimals.Keys;
    public static bool IsSupported(string? currency) => currency is not null && Decimals.ContainsKey(currency);

    public static decimal ToMajor(long amount, string currency) => amount / (decimal)Math.Pow(10, Decimals[currency]);

    /// <summary>For providers that count in whole units, like 50.00. Anything finer than our smallest unit is not a real amount, so it gives -1.</summary>
    public static long FromMajor(decimal amount, string currency)
    {
        if (!IsSupported(currency)) return -1;
        var smallest = amount * (decimal)Math.Pow(10, Decimals[currency]);
        return smallest == decimal.Truncate(smallest) ? (long)smallest : -1;
    }

    /// <summary>Like 5000 or 49.5, with no commas.</summary>
    public static string ToMajorText(long amount, string currency) => ToMajor(amount, currency).ToString("0.##", CultureInfo.InvariantCulture);

    public static string Format(long amount, string currency)
        => $"{currency} {ToMajor(amount, currency).ToString("N" + Decimals[currency], CultureInfo.InvariantCulture)}";

    /// <summary>A share of an amount in basis points (100 = 1%), rounded to the nearest unit.</summary>
    public static long Share(long amount, int basisPoints)
        => (long)Math.Round(amount * (decimal)basisPoints / 10_000m, MidpointRounding.AwayFromZero);
}
