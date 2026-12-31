namespace Hydronom.Simulation.Basin;

/// <summary>What the basin is like when the mission begins. All numbers are assumptions of the scenario.</summary>
/// <param name="Variant">"normal", "storm" or "torrent". It only names the numbers; nothing asks for it.</param>
/// <param name="StartHour">Local solar time.</param>
/// <param name="SoilWater">Share of the pores near the surface that are full of water.</param>
/// <param name="FlowFactor">Water in the rivers against an ordinary day.</param>
public sealed record BasinSpec(int Seed, string Variant, double StartHour, double RainMmPerHour, double SoilWater, double FlowFactor, double FogVisibilityM = 20000);

/// <summary>One change that lasts from a second to another, with a ramp at both ends.</summary>
public readonly record struct WeatherChange(string Kind, double FromS, double ToS, double Amount);

public readonly record struct BasinState(double RainMmPerHour, double SoilWater, double FlowFactor, double RiseM, double VisibilityM, double WaterVisibilityM, double TurbidityNtu,
    double SunElevationDeg, double SunAzimuthDeg, double LightLux, double CloudShare);

/// <summary>
/// Weather and water of the basin over time. Every number acts on something else:
/// rain fills the soil and, later, the rivers, and shortens the sight; wet soil costs grip and lets a tyre sink; more water in the river raises its surface,
/// makes it faster and muddier; the sun decides how much a camera sees. Cloud is only light. The push of the falling rain on a hull is left out: it is below a thousandth of its drag.
/// </summary>
public sealed class BasinWeather(BasinSpec spec)
{
    private const double PoresMm = 40, DrainS = 6 * 3600, RiverDelayS = 2400, RunoffPerMm = 0.012, ChannelDepthM = 5.0, StepS = 5;
    private readonly List<WeatherChange> _changes = [];
    private double _at, _soil = spec.SoilWater, _runoff, _flow;

    public BasinSpec Spec => spec;

    /// <param name="kind">"Rain" adds mm/h, "Flood" adds to the flow factor, "Fog" sets the greatest visibility in m.</param>
    public void Add(string kind, double fromS, double toS, double amount) => _changes.Add(new(kind, fromS, toS, amount));

    private static double Share(in WeatherChange c, double t)
    {
        double ramp = Math.Clamp((c.ToS - c.FromS) / 4, 5, 240);
        return Math.Clamp((t - c.FromS) / ramp, 0, 1) * Math.Clamp((c.ToS - t) / ramp, 0, 1);
    }

    private double Sum(string kind, double t) { double s = 0; foreach (var c in _changes) if (c.Kind == kind) s += c.Amount * Share(c, t); return s; }
    public double Rain(double t) => Math.Max(0, spec.RainMmPerHour + Sum("Rain", t));

    /// <summary>The state at a time. Time only runs forward; soil and river remember the rain.</summary>
    public BasinState At(double t)
    {
        for (; _at + StepS <= t; _at += StepS)
        {
            double fallen = Rain(_at) * StepS / 3600, room = Math.Max(0, 1 - _soil), taken = Math.Min(room, fallen / PoresMm);
            _soil = Math.Clamp(_soil + taken * (0.4 + 0.6 * room) - _soil * StepS / DrainS, 0, 1);
            // What the soil does not take runs off and reaches the river late. A flood wave from the valleys above comes on top.
            _runoff += (fallen * (0.35 + 0.65 * _soil) * RunoffPerMm * RiverDelayS / StepS - _runoff) * StepS / RiverDelayS;
            _flow += (Sum("Flood", _at) - _flow) * StepS / 300;
        }
        double rain = Rain(t), factor = spec.FlowFactor + _runoff + _flow;
        // A wide channel: the depth goes with Q^0.6, the speed with Q^0.4 (Manning).
        double rise = ChannelDepthM * (Math.Pow(factor, 0.6) - Math.Pow(spec.FlowFactor, 0.6)), mud = 28 * factor * factor + 1.5 * rain;
        double fog = spec.FogVisibilityM;
        foreach (var c in _changes) if (c.Kind == "Fog" && Share(c, t) is > 0 and var k) fog = Math.Min(fog, Math.Exp(Math.Log(spec.FogVisibilityM) + k * (Math.Log(c.Amount) - Math.Log(spec.FogVisibilityM))));
        // Rain takes 0.365 R^0.63 of the light per kilometer (Atlas 1953); 3.912 is the contrast at which an eye loses a mark.
        double extinction = 3.912 / fog + 0.365 * Math.Pow(rain, 0.63) / 1000, cloud = Math.Clamp(0.35 + 0.05 * rain, 0, 1);
        var (up, round) = Sun(spec.StartHour + t / 3600);
        double clear = up > -6 ? up > 0 ? 120000 * Math.Pow(Math.Sin(up * Math.PI / 180), 1.15) + 400 : 400 * Math.Exp(up) : 1;
        return new(rain, _soil, factor, rise, 3.912 / extinction, 14 / (1 + mud / 12), mud, up, round, clear * (1 - 0.75 * cloud), cloud);
    }

    /// <summary>Height and direction of the sun at 41° north in the middle of April.</summary>
    public static (double ElevationDeg, double AzimuthDeg) Sun(double solarHour)
    {
        const double lat = 41 * Math.PI / 180, dec = 9.5 * Math.PI / 180;
        double h = (solarHour - 12) * 15 * Math.PI / 180, up = Math.Asin(Math.Sin(lat) * Math.Sin(dec) + Math.Cos(lat) * Math.Cos(dec) * Math.Cos(h));
        double az = Math.Atan2(-Math.Sin(h), Math.Cos(lat) * Math.Tan(dec) - Math.Sin(lat) * Math.Cos(h));
        return (up * 180 / Math.PI, (az * 180 / Math.PI + 360) % 360);
    }

    // ---- What a wheel finds ----

    /// <summary>
    /// Grip and rolling resistance of a tyre. Dry values are usual figures for the surface; water takes a third of the grip of asphalt and half of that of soil,
    /// and a tyre sinks into wet soil. The shape in between is an assumption.
    /// </summary>
    public static (double Grip, double Rolling) Tyre(BasinCover cover, double soilWater, double rainMmPerHour)
    {
        double wet = Math.Clamp(Math.Max(rainMmPerHour / 4, soilWater - 0.35), 0, 1), soft = Math.Clamp((soilWater - 0.45) / 0.55, 0, 1);
        return cover switch
        {
            BasinCover.Asphalt => (0.85 - 0.28 * wet, 0.015),
            BasinCover.Dirt => (0.68 - 0.30 * soft, 0.04 + 0.07 * soft),
            BasinCover.Village => (0.70 - 0.25 * soft, 0.035 + 0.04 * soft),
            BasinCover.Meadow => (0.60 - 0.30 * soft, 0.07 + 0.11 * soft),
            BasinCover.Field => (0.55 - 0.33 * soft, 0.09 + 0.17 * soft),
            BasinCover.Shore => (0.48 - 0.25 * soft, 0.12 + 0.16 * soft),
            BasinCover.Rock => (0.65 - 0.20 * wet, 0.05),
            // Undergrowth slows a small vehicle to a crawl. It is a resistance and not a wall: whoever got in can get out again.
            BasinCover.Forest => (0.50 - 0.20 * soft, 0.28),
            _ => (0.30, 0.45)
        };
    }

    /// <summary>Contrast that a camera has left at this light: 1 by day, falling below 400 lux, a tenth at night.</summary>
    public static double CameraShare(double lux) => Math.Clamp(0.1 + 0.9 * Math.Log10(1 + lux / 4) / Math.Log10(101), 0.1, 1);
}
