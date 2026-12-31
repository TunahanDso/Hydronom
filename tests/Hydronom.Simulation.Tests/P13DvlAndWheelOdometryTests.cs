using System;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13.2 Section 4: Physical unit tests for DERUN UnderwaterDvlSensorModel and ARAZİ WheelOdometrySensorModel.
/// </summary>
public sealed class P13DvlAndWheelOdometryTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void UnderwaterDvl_ModelsBottomLock_WaterTrackCurrentBias_OutOfWater_AndDropout()
    {
        var world = new ConfluenceReferenceWorld();
        var dvl = new UnderwaterDvlSensorModel(new SensorPhysicsParameters
        {
            SensorId = "dvl_derun", VehicleId = "derun-01", CoordinateFrame = "base_link",
            RateHz = 5.0, NoiseStd = 0.02, DropoutProbability = 0.0, PowerConsumptionWatts = 6.0
        }, seed: 1411, minBottomLockAltitudeM: 0.4, maxBottomLockAltitudeM: 25.0);

        // 1. Out of water -> invalid!
        var dry = dvl.Sample(world, new Vec3(0, 0, 2.0), new Vec3(1.5, 0, 0), 0, 0, 0, T0, 0, 0.2);
        Assert.False(dry.Valid);
        Assert.Equal("DVL_OUT_OF_WATER", dry.InvalidReason);
        Assert.Null(dvl.ToCoreSensorSample(dry));

        // 2. Submerged in main river channel -> valid Bottom Lock measuring ground-referenced velocity
        var bottomLock = dvl.Sample(world, new Vec3(0, 0, -4.0), new Vec3(1.8, 0.0, 0.0), 0, 0, 0, T0.AddSeconds(0.2), 0.2, 0.2);
        Assert.True(bottomLock.Valid);
        Assert.True(bottomLock.BottomLock);
        Assert.Equal(DvlTrackingMode.BottomLock, bottomLock.TrackingMode);
        Assert.NotNull(bottomLock.AltitudeAboveBottomM);
        Assert.True(Math.Abs(bottomLock.MeasuredBodyVelocityMps.X - 1.8) < 0.2);
        Assert.NotNull(dvl.ToCoreSensorSample(bottomLock));

        // 3. Water-track fallback (forced bottom-lock loss) -> biased by river current (~0.85 m/s along +X)!
        var waterTrack = dvl.Sample(world, new Vec3(0, 0, -4.0), new Vec3(1.8, 0.0, 0.0), 0, 0, 0, T0.AddSeconds(0.4), 0.4, 0.2, forceBottomLockLoss: true);
        Assert.True(waterTrack.Valid);
        Assert.False(waterTrack.BottomLock);
        Assert.Equal(DvlTrackingMode.WaterTrack, waterTrack.TrackingMode);
        Assert.True(waterTrack.MeasuredBodyVelocityMps.X < bottomLock.MeasuredBodyVelocityMps.X - 0.35,
            $"Water-track speed ({waterTrack.MeasuredBodyVelocityMps.X:F2}) should reflect river current bias vs bottom-lock ({bottomLock.MeasuredBodyVelocityMps.X:F2}).");

        // 4. Forced dropout -> invalid
        var drop = dvl.Sample(world, new Vec3(0, 0, -4.0), new Vec3(1.8, 0, 0), 0, 0, 0, T0.AddSeconds(0.6), 0.6, 0.2, forceCompleteDropout: true);
        Assert.False(drop.Valid);
        Assert.Equal("FORCED_DVL_DROPOUT", drop.InvalidReason);
    }

    [Fact]
    public void WheelOdometry_ModelsTickQuantization_SlipMudSlope_Patinaj_AndEncoderFaults()
    {
        var world = new ConfluenceReferenceWorld();
        var odom = new WheelOdometrySensorModel(new SensorPhysicsParameters
        {
            SensorId = "wheel_arazi", VehicleId = "arazi-01", CoordinateFrame = "base_link",
            RateHz = 10.0, NoiseStd = 0.01, DropoutProbability = 0.0, PowerConsumptionWatts = 0.5
        }, wheelRadiusM: 0.22, ticksPerRevolution: 1024, baseSlipRatio: 0.02, seed: 1421);

        // 1. Nominal firm ground -> quantized ticks proportional to speed
        var nominal = odom.Sample(world, new Vec3(-50, -120, 3.0), new Vec3(2.0, 0, 0), 0, T0, 0.0, 0.1);
        Assert.True(nominal.Valid);
        Assert.True(nominal.DeltaTicks > 100);
        Assert.True(Math.Abs(nominal.MeasuredLinearSpeedMps - 2.04) < 0.25);
        Assert.NotNull(odom.ToCoreSensorSample(nominal));

        // 2. Muddy terrain increases effective slip -> higher reported wheel speed than true ground speed
        var mud = odom.Sample(world, new Vec3(-50, -120, 3.0), new Vec3(2.0, 0, 0), 0, T0.AddSeconds(0.1), 0.1, 0.1,
            new WheelOdometryFaultOptions(MudFactor01: 0.85));
        Assert.True(mud.EffectiveSlipRatio > nominal.EffectiveSlipRatio + 0.20);
        Assert.True(mud.MeasuredLinearSpeedMps > nominal.MeasuredLinearSpeedMps + 0.35);

        // 3. Wheel spin (patinaj) -> dramatic over-speed reading flagged
        var patinaj = odom.Sample(world, new Vec3(-50, -120, 3.0), new Vec3(1.0, 0, 0), 0, T0.AddSeconds(0.2), 0.2, 0.1,
            new WheelOdometryFaultOptions(WheelSpinPatinaj: true));
        Assert.True(patinaj.WheelSpinDetected);
        Assert.True(patinaj.MeasuredLinearSpeedMps > 3.0);

        // 4. Encoder stuck fault -> zero delta ticks while moving
        var stuck = odom.Sample(world, new Vec3(-50, -120, 3.0), new Vec3(2.0, 0, 0), 0, T0.AddSeconds(0.3), 0.3, 0.1,
            new WheelOdometryFaultOptions(EncoderStuckFault: true));
        Assert.Equal(0, stuck.DeltaTicks);
        Assert.Equal("ENCODER_STUCK", stuck.FaultReason);

        // 5. Encoder open-circuit -> invalid sample
        var openCkt = odom.Sample(world, new Vec3(-50, -120, 3.0), new Vec3(2.0, 0, 0), 0, T0.AddSeconds(0.4), 0.4, 0.1,
            new WheelOdometryFaultOptions(EncoderOpenCircuit: true));
        Assert.False(openCkt.Valid);
        Assert.Null(odom.ToCoreSensorSample(openCkt));
    }
}
