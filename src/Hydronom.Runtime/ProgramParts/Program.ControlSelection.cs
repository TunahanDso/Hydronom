using System;

partial class Program
{
    /// <summary>
    /// Manual control eksen limitleri.
    /// </summary>
    private readonly record struct ManualControlLimits(
        double MaxFxN,
        double MaxFyN,
        double MaxFzN,
        double MaxTxNm,
        double MaxTyNm,
        double MaxTzNm
    );

    /// <summary>
    /// Manual control limitlerini config'ten okur.
    /// </summary>
    private static ManualControlLimits ReadManualControlLimits(Microsoft.Extensions.Configuration.IConfiguration config)
    {
        return new ManualControlLimits(
            MaxFxN: ReadDouble(config, "Control:Manual:MaxFxN", 24.0),
            MaxFyN: ReadDouble(config, "Control:Manual:MaxFyN", 12.0),
            MaxFzN: ReadDouble(config, "Control:Manual:MaxFzN", 35.0),
            MaxTxNm: ReadDouble(config, "Control:Manual:MaxTxNm", 5.0),
            MaxTyNm: ReadDouble(config, "Control:Manual:MaxTyNm", 7.0),
            MaxTzNm: ReadDouble(config, "Control:Manual:MaxTzNm", 8.0)
        );
    }
}
