using System;
using System.Globalization;
using Microsoft.Extensions.Configuration;

partial class Program
{
    /// <summary>
    /// Config iÃ§inden double deÄŸer okur.
    /// Ã–nce invariant culture, sonra mevcut culture denenir.
    /// Okunamazsa fallback dÃ¶ner.
    /// </summary>
    private static double ReadDouble(IConfiguration config, string key, double fallback)
    {
        var value = config[key];

        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        if (double.TryParse(
                value,
                NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture,
                out var invariantResult))
        {
            return invariantResult;
        }

        if (double.TryParse(
                value,
                NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.CurrentCulture,
                out var currentCultureResult))
        {
            return currentCultureResult;
        }

        return fallback;
    }

    /// <summary>
    /// Config iÃ§inden nullable double deÄŸer okur.
    /// DeÄŸer yoksa veya parse edilemezse null dÃ¶ner.
    /// </summary>
    private static double? ReadNullableDouble(IConfiguration config, string key)
    {
        var value = config[key];

        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (double.TryParse(
                value,
                NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture,
                out var invariantResult))
        {
            return invariantResult;
        }

        if (double.TryParse(
                value,
                NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.CurrentCulture,
                out var currentCultureResult))
        {
            return currentCultureResult;
        }

        return null;
    }

    /// <summary>
    /// Config iÃ§inden int deÄŸer okur.
    /// Okunamazsa fallback dÃ¶ner.
    /// </summary>
    private static int ReadInt(IConfiguration config, string key, int fallback)
    {
        var value = config[key];

        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        if (int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var invariantResult))
        {
            return invariantResult;
        }

        if (int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.CurrentCulture,
                out var currentCultureResult))
        {
            return currentCultureResult;
        }

        return fallback;
    }

    /// <summary>
    /// Config iÃ§inden nullable bool deÄŸer okur.
    /// DeÄŸer yoksa veya parse edilemezse null dÃ¶ner.
    /// </summary>
    private static bool? ReadNullableBool(IConfiguration config, string key)
    {
        var value = config[key];

        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (bool.TryParse(value, out var result))
            return result;

        return null;
    }

    /// <summary>
    /// Config iÃ§inden bool deÄŸer okur.
    /// Okunamazsa fallback dÃ¶ner.
    /// </summary>
    private static bool ReadBool(IConfiguration config, string key, bool fallback)
    {
        var value = config[key];

        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        if (bool.TryParse(value, out var result))
            return result;

        return fallback;
    }

    /// <summary>
    /// Config iÃ§inden string deÄŸer okur.
    /// BoÅŸsa fallback dÃ¶ner.
    /// </summary>
    private static string ReadString(IConfiguration config, string key, string fallback)
    {
        var value = config[key];

        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        return value.Trim();
    }

    /// <summary>
    /// Config iÃ§inden enum deÄŸer okur.
    /// Okunamazsa fallback dÃ¶ner.
    /// </summary>
    private static TEnum ReadEnum<TEnum>(IConfiguration config, string key, TEnum fallback)
        where TEnum : struct, Enum
    {
        var value = config[key];

        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        if (Enum.TryParse<TEnum>(value, ignoreCase: true, out var result))
            return result;

        return fallback;
    }

    /// <summary>
    /// Double deÄŸeri gÃ¼venli aralÄ±ÄŸa Ã§eker.
    /// NaN/Infinity gelirse fallback dÃ¶ner.
    /// </summary>
    private static double ClampDouble(double value, double min, double max, double fallback)
    {
        if (!double.IsFinite(value))
            return fallback;

        return Math.Clamp(value, min, max);
    }

    /// <summary>
    /// Int deÄŸeri gÃ¼venli aralÄ±ÄŸa Ã§eker.
    /// </summary>
    private static int ClampInt(int value, int min, int max)
    {
        return Math.Clamp(value, min, max);
    }

    /// <summary>
    /// Anahtar yoksa fallback döner; anahtar açıkça verilmiş ancak sonlu sayısal değilse reddeder.
    /// </summary>
    private static double ReadStrictDouble(IConfiguration config, string key, double fallback)
    {
        var value = config[key];
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        if ((double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) ||
             double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out parsed)) &&
            double.IsFinite(parsed))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Invalid numeric configuration '{key}'='{value}'.");
    }

    /// <summary>
    /// Anahtar yoksa fallback döner; anahtar açıkça verilmiş ancak geçerli tam sayı değilse reddeder.
    /// </summary>
    private static int ReadStrictInt(IConfiguration config, string key, int fallback)
    {
        var value = config[key];
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out parsed))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Invalid integer configuration '{key}'='{value}'.");
    }

    /// <summary>
    /// Anahtar yoksa veya boşsa null döner; açıkça verilmiş ancak geçerli tam sayı değilse reddeder.
    /// </summary>
    private static int? ReadStrictNullableInt(IConfiguration config, string key)
    {
        var value = config[key];
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out parsed))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Invalid integer configuration '{key}'='{value}'.");
    }
}
