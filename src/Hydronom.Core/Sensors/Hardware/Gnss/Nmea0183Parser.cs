using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Hydronom.Core.Sensors.Hardware.Gnss;

public enum NmeaSentenceKind
{
    Unknown = 0,
    Gga = 1,
    Rmc = 2,
    Gsa = 3,
    Gsv = 4
}

public sealed record NmeaGgaData(
    string Talker,
    TimeOnly UtcTime,
    double LatitudeDeg,
    double LongitudeDeg,
    int FixQuality,
    int SatellitesUsed,
    double? Hdop,
    double? AltitudeMeters,
    double? GeoidSeparationMeters)
{
    /// <summary>
    /// Aligned with Hydronom P08 offline GNSS probe: measured fixes are 1 (GPS), 2 (DGPS), 4 (RTK Fixed), 5 (RTK Float).
    /// </summary>
    public bool HasMeasuredFix => FixQuality is 1 or 2 or 4 or 5;
}

public sealed record NmeaRmcData(
    string Talker,
    TimeOnly UtcTime,
    DateOnly? UtcDate,
    bool IsActiveValid,
    double? LatitudeDeg,
    double? LongitudeDeg,
    double? SpeedMps,
    double? CourseOverGroundDeg);

public sealed record NmeaGsaData(
    string Talker,
    char SelectionMode,
    int FixMode, // 1=No fix, 2=2D, 3=3D
    IReadOnlyList<int> SatellitePrns,
    double? Pdop,
    double? Hdop,
    double? Vdop);

public sealed record NmeaGsvSatellite(int Prn, int? ElevationDeg, int? AzimuthDeg, int? SnrDbHz);

public sealed record NmeaGsvData(
    string Talker,
    int TotalMessages,
    int MessageNumber,
    int SatellitesInView,
    IReadOnlyList<NmeaGsvSatellite> Satellites);

public sealed record NmeaParseResult(
    bool Success,
    NmeaSentenceKind Kind,
    string ErrorCode,
    NmeaGgaData? Gga = null,
    NmeaRmcData? Rmc = null,
    NmeaGsaData? Gsa = null,
    NmeaGsvData? Gsv = null);

/// <summary>
/// P10 Section 3: Strict NMEA 0183 parser supporting GGA, RMC, GSA, and GSV across multi-constellation
/// talkers (GP, GN, GL, GA, GB, BD) with XOR checksum validation, printable-ASCII guard, range checks,
/// and knot-to-m/s SI unit conversion. Consistent with Hydronom P08's read-only GGA continuity probe.
/// </summary>
public static class Nmea0183Parser
{
    public const int MaxSentenceBytes = 256;
    private const double KnotsToMetersPerSecond = 0.5144444444444445;

    private static readonly HashSet<string> KnownTalkers = new(StringComparer.Ordinal)
    {
        "GP", "GN", "GL", "GA", "GB", "BD", "GQ"
    };

    public static byte ComputeXorChecksum(ReadOnlySpan<char> body)
    {
        byte crc = 0;
        for (int i = 0; i < body.Length; i++)
            crc ^= (byte)body[i];
        return crc;
    }

    public static string FrameWithChecksum(string bodyWithoutDollarOrStar)
    {
        byte crc = ComputeXorChecksum(bodyWithoutDollarOrStar.AsSpan());
        return $"${bodyWithoutDollarOrStar}*{crc:X2}\r\n";
    }

    public static NmeaParseResult ParseLine(string? rawLine)
    {
        if (string.IsNullOrEmpty(rawLine))
            return Fail("EMPTY_LINE");

        string trimmed = rawLine.TrimEnd('\r', '\n');
        if (trimmed.Length == 0)
            return Fail("EMPTY_LINE");
        if (trimmed.Length > MaxSentenceBytes)
            return Fail("OVERSIZE_SENTENCE");

        if (trimmed[0] != '$')
            return Fail("FRAMING_MISSING_DOLLAR");

        int starIdx = trimmed.IndexOf('*');
        if (starIdx <= 1 || starIdx != trimmed.LastIndexOf('*') || starIdx + 3 != trimmed.Length)
            return Fail("FRAMING_INVALID_CHECKSUM_DELIMITER");

        ReadOnlySpan<char> body = trimmed.AsSpan(1, starIdx - 1);
        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c < 32 || c > 126)
                return Fail("ENCODING_NON_ASCII");
        }

        ReadOnlySpan<char> hex = trimmed.AsSpan(starIdx + 1, 2);
        if (!byte.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte providedChecksum))
            return Fail("CHECKSUM_INVALID_HEX");

        byte computedChecksum = ComputeXorChecksum(body);
        if (providedChecksum != computedChecksum)
            return Fail("CHECKSUM_MISMATCH");

        string[] fields = body.ToString().Split(',');
        if (fields.Length < 2 || fields[0].Length != 5)
            return Fail("INVALID_HEADER");

        string talker = fields[0][..2];
        string formatter = fields[0][2..];
        if (!KnownTalkers.Contains(talker))
            return new NmeaParseResult(true, NmeaSentenceKind.Unknown, "UNSUPPORTED_TALKER");

        return formatter switch
        {
            "GGA" => ParseGga(talker, fields),
            "RMC" => ParseRmc(talker, fields),
            "GSA" => ParseGsa(talker, fields),
            "GSV" => ParseGsv(talker, fields),
            _ => new NmeaParseResult(true, NmeaSentenceKind.Unknown, "OTHER_SENTENCE")
        };
    }

    private static NmeaParseResult ParseGga(string talker, string[] f)
    {
        if (f.Length < 10)
            return Fail("GGA_INSUFFICIENT_FIELDS");

        if (!TryParseUtcTime(f[1], out var utcTime))
            return Fail("GGA_INVALID_UTC");

        if (!int.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int fixQuality) ||
            fixQuality < 0 || fixQuality > 9)
        {
            return Fail("GGA_INVALID_FIX_QUALITY");
        }

        int sats = 0;
        if (!string.IsNullOrEmpty(f[7]) &&
            (!int.TryParse(f[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out sats) || sats < 0 || sats > 99))
        {
            return Fail("GGA_INVALID_SATELLITES");
        }

        double? hdop = null;
        if (!string.IsNullOrEmpty(f[8]))
        {
            if (!TryParseFiniteDouble(f[8], out double h) || h < 0)
                return Fail("GGA_INVALID_HDOP");
            hdop = h;
        }

        double? alt = null;
        if (!string.IsNullOrEmpty(f[9]))
        {
            if (!TryParseFiniteDouble(f[9], out double a))
                return Fail("GGA_INVALID_ALTITUDE");
            alt = a;
        }

        double? geoid = null;
        if (f.Length > 11 && !string.IsNullOrEmpty(f[11]))
        {
            if (TryParseFiniteDouble(f[11], out double g))
                geoid = g;
        }

        double lat = double.NaN;
        double lon = double.NaN;
        if (fixQuality is 1 or 2 or 4 or 5)
        {
            if (!TryParseCoordinate(f[2], f[3], 2, "NS", 90.0, out lat))
                return Fail("GGA_INVALID_LATITUDE");
            if (!TryParseCoordinate(f[4], f[5], 3, "EW", 180.0, out lon))
                return Fail("GGA_INVALID_LONGITUDE");
        }
        else
        {
            if (!string.IsNullOrEmpty(f[2]) && !string.IsNullOrEmpty(f[3]))
                TryParseCoordinate(f[2], f[3], 2, "NS", 90.0, out lat);
            if (!string.IsNullOrEmpty(f[4]) && !string.IsNullOrEmpty(f[5]))
                TryParseCoordinate(f[4], f[5], 3, "EW", 180.0, out lon);
        }

        return new NmeaParseResult(
            Success: true,
            Kind: NmeaSentenceKind.Gga,
            ErrorCode: string.Empty,
            Gga: new NmeaGgaData(talker, utcTime, lat, lon, fixQuality, sats, hdop, alt, geoid));
    }

    private static NmeaParseResult ParseRmc(string talker, string[] f)
    {
        if (f.Length < 10)
            return Fail("RMC_INSUFFICIENT_FIELDS");

        if (!TryParseUtcTime(f[1], out var utcTime))
            return Fail("RMC_INVALID_UTC");

        string status = f[2];
        if (status != "A" && status != "V")
            return Fail("RMC_INVALID_STATUS");
        bool valid = status == "A";

        double? lat = null;
        double? lon = null;
        if (valid)
        {
            if (!TryParseCoordinate(f[3], f[4], 2, "NS", 90.0, out double la))
                return Fail("RMC_INVALID_LATITUDE");
            if (!TryParseCoordinate(f[5], f[6], 3, "EW", 180.0, out double lo))
                return Fail("RMC_INVALID_LONGITUDE");
            lat = la;
            lon = lo;
        }

        double? speedMps = null;
        if (!string.IsNullOrEmpty(f[7]))
        {
            if (!TryParseFiniteDouble(f[7], out double knots) || knots < 0)
                return Fail("RMC_INVALID_SPEED");
            speedMps = knots * KnotsToMetersPerSecond;
        }

        double? courseDeg = null;
        if (!string.IsNullOrEmpty(f[8]))
        {
            if (!TryParseFiniteDouble(f[8], out double cog) || cog < 0 || cog > 360.0)
                return Fail("RMC_INVALID_COURSE");
            courseDeg = cog;
        }

        DateOnly? utcDate = null;
        if (!string.IsNullOrEmpty(f[9]))
        {
            if (!TryParseUtcDate(f[9], out var parsedDate))
                return Fail("RMC_INVALID_DATE");
            utcDate = parsedDate;
        }

        return new NmeaParseResult(
            Success: true,
            Kind: NmeaSentenceKind.Rmc,
            ErrorCode: string.Empty,
            Rmc: new NmeaRmcData(talker, utcTime, utcDate, valid, lat, lon, speedMps, courseDeg));
    }

    private static NmeaParseResult ParseGsa(string talker, string[] f)
    {
        if (f.Length < 18)
            return Fail("GSA_INSUFFICIENT_FIELDS");

        char selMode = f[1].Length == 1 ? f[1][0] : '?';
        if (selMode != 'A' && selMode != 'M')
            return Fail("GSA_INVALID_SELECTION_MODE");

        if (!int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int fixMode) ||
            fixMode < 1 || fixMode > 3)
        {
            return Fail("GSA_INVALID_FIX_MODE");
        }

        var prns = new List<int>(12);
        for (int i = 3; i <= 14; i++)
        {
            if (!string.IsNullOrEmpty(f[i]) &&
                int.TryParse(f[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int prn) &&
                prn > 0)
            {
                prns.Add(prn);
            }
        }

        double? pdop = ParseOptionalNonNegative(f[15], out bool pdopOk);
        double? hdop = ParseOptionalNonNegative(f[16], out bool hdopOk);
        double? vdop = ParseOptionalNonNegative(f[17], out bool vdopOk);
        if (!pdopOk || !hdopOk || !vdopOk)
            return Fail("GSA_INVALID_DOP");

        return new NmeaParseResult(
            Success: true,
            Kind: NmeaSentenceKind.Gsa,
            ErrorCode: string.Empty,
            Gsa: new NmeaGsaData(talker, selMode, fixMode, prns, pdop, hdop, vdop));
    }

    private static NmeaParseResult ParseGsv(string talker, string[] f)
    {
        if (f.Length < 4)
            return Fail("GSV_INSUFFICIENT_FIELDS");

        if (!int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int totalMsgs) || totalMsgs < 1 || totalMsgs > 9)
            return Fail("GSV_INVALID_TOTAL_MESSAGES");
        if (!int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int msgNum) || msgNum < 1 || msgNum > totalMsgs)
            return Fail("GSV_INVALID_MESSAGE_NUMBER");
        if (!int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int inView) || inView < 0 || inView > 99)
            return Fail("GSV_INVALID_SATS_IN_VIEW");

        var sats = new List<NmeaGsvSatellite>(4);
        for (int i = 4; i + 3 < f.Length; i += 4)
        {
            if (string.IsNullOrEmpty(f[i]))
                continue;
            if (!int.TryParse(f[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int prn) || prn <= 0)
                continue;

            int? elev = int.TryParse(f[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int e) ? e : null;
            int? azim = int.TryParse(f[i + 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int a) ? a : null;
            int? snr = int.TryParse(f[i + 3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) ? s : null;
            sats.Add(new NmeaGsvSatellite(prn, elev, azim, snr));
        }

        return new NmeaParseResult(
            Success: true,
            Kind: NmeaSentenceKind.Gsv,
            ErrorCode: string.Empty,
            Gsv: new NmeaGsvData(talker, totalMsgs, msgNum, inView, sats));
    }

    private static bool TryParseUtcTime(string raw, out TimeOnly time)
    {
        time = default;
        if (string.IsNullOrEmpty(raw) || raw.Length < 6)
            return false;

        if (!int.TryParse(raw.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hh) ||
            !int.TryParse(raw.AsSpan(2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int mm) ||
            !double.TryParse(raw.AsSpan(4), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double ss))
        {
            return false;
        }

        if (hh < 0 || hh > 23 || mm < 0 || mm > 59 || !double.IsFinite(ss) || ss < 0 || ss >= 60.0)
            return false;

        int wholeSec = (int)Math.Floor(ss);
        int millis = (int)Math.Round((ss - wholeSec) * 1000.0);
        if (millis >= 1000)
        {
            millis -= 1000;
            wholeSec++;
            if (wholeSec >= 60)
                return false;
        }

        time = new TimeOnly(hh, mm, wholeSec, millis);
        return true;
    }

    private static bool TryParseUtcDate(string raw, out DateOnly date)
    {
        date = default;
        if (raw.Length != 6)
            return false;

        if (!int.TryParse(raw.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int dd) ||
            !int.TryParse(raw.AsSpan(2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int mo) ||
            !int.TryParse(raw.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int yy))
        {
            return false;
        }

        int fullYear = yy >= 80 ? 1900 + yy : 2000 + yy;
        try
        {
            date = new DateOnly(fullYear, mo, dd);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryParseCoordinate(
        string value,
        string hemisphere,
        int degreeDigits,
        string validHemispheres,
        double maxDegrees,
        out double decimalDegrees)
    {
        decimalDegrees = double.NaN;
        if (string.IsNullOrEmpty(value) || hemisphere.Length != 1 || !validHemispheres.Contains(hemisphere[0]))
            return false;

        if (value.Length < degreeDigits + 2)
            return false;

        if (!int.TryParse(value.AsSpan(0, degreeDigits), NumberStyles.None, CultureInfo.InvariantCulture, out int deg))
            return false;

        if (!double.TryParse(value.AsSpan(degreeDigits), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double minutes))
            return false;

        if (!double.IsFinite(minutes) || minutes < 0.0 || minutes >= 60.0)
            return false;
        if (deg < 0 || deg > maxDegrees || (deg == (int)maxDegrees && minutes > 0.0))
            return false;

        double signed = deg + minutes / 60.0;
        if (hemisphere[0] == 'S' || hemisphere[0] == 'W')
            signed = -signed;

        decimalDegrees = signed;
        return true;
    }

    private static bool TryParseFiniteDouble(string raw, out double val) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out val) && double.IsFinite(val);

    private static double? ParseOptionalNonNegative(string raw, out bool ok)
    {
        if (string.IsNullOrEmpty(raw))
        {
            ok = true;
            return null;
        }
        if (TryParseFiniteDouble(raw, out double v) && v >= 0)
        {
            ok = true;
            return v;
        }
        ok = false;
        return null;
    }

    private static NmeaParseResult Fail(string code) =>
        new(false, NmeaSentenceKind.Unknown, code);
}
