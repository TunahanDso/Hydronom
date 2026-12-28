using System.Globalization;

namespace Hydronom.Studio.Client.Localization;

/// <summary>Reads and writes numbers the same way in every regional setting. A point or a comma starts the decimals; there is no digit grouping.</summary>
public static class DecimalText
{
    public static decimal Parse(string text) =>
        decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
            ? value : throw new FormatException($"'{text}' is not a number");

    public static string Write(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
