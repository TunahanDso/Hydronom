using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

public sealed class RuntimeStatusV1Tests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private static RuntimeStatusV1 CreateValidConnected() => new()
    {
        SchemaVersion = RuntimeStatusV1.Version,
        ObservedUtc = BaseUtc,
        RuntimeConnected = true,
        LastIngressUtc = BaseUtc.AddMilliseconds(-50),
        LastVehicleTelemetryUtc = BaseUtc.AddMilliseconds(-100),
        ObservedVehicleId = "hydronom-uuv-main",
        ReceivedMessages = 42,
        RuntimeSensorHealthy = true,
        LastRuntimeSensorObservationUtc = BaseUtc.AddMilliseconds(-80)
    };

    [Fact]
    public void IsValid_ReturnsTrue_ForConnectedAndDisconnectedValidSnapshots()
    {
        Assert.True(CreateValidConnected().IsValid());

        var disconnected = new RuntimeStatusV1
        {
            SchemaVersion = RuntimeStatusV1.Version,
            ObservedUtc = BaseUtc,
            RuntimeConnected = false,
            LastIngressUtc = null,
            LastVehicleTelemetryUtc = null,
            ObservedVehicleId = null,
            ReceivedMessages = 0,
            RuntimeSensorHealthy = null,
            LastRuntimeSensorObservationUtc = null
        };

        Assert.True(disconnected.IsValid());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-1)]
    public void IsValid_RejectsUnsupportedSchemaVersion(int version)
    {
        var status = CreateValidConnected() with { SchemaVersion = version };
        Assert.False(status.IsValid());
    }

    [Fact]
    public void IsValid_RejectsNonUtcOrDefaultObservedTimestamp()
    {
        var nonUtc = CreateValidConnected() with
        {
            ObservedUtc = new DateTimeOffset(2026, 12, 27, 15, 0, 0, TimeSpan.FromHours(3))
        };
        Assert.False(nonUtc.IsValid());

        var defaultTime = CreateValidConnected() with { ObservedUtc = default };
        Assert.False(defaultTime.IsValid());
    }

    [Fact]
    public void IsValid_RejectsNegativeMessageCountAndFutureObservationTimes()
    {
        var negativeCount = CreateValidConnected() with { ReceivedMessages = -1 };
        Assert.False(negativeCount.IsValid());

        var futureIngress = CreateValidConnected() with { LastIngressUtc = BaseUtc.AddMilliseconds(1) };
        Assert.False(futureIngress.IsValid());

        var futureTelemetry = CreateValidConnected() with { LastVehicleTelemetryUtc = BaseUtc.AddSeconds(1) };
        Assert.False(futureTelemetry.IsValid());

        var futureSensor = CreateValidConnected() with { LastRuntimeSensorObservationUtc = BaseUtc.AddMilliseconds(5) };
        Assert.False(futureSensor.IsValid());
    }

    [Fact]
    public void IsValid_RejectsInconsistentSensorHealthOrUnobservedVehicleId()
    {
        var healthWithoutTime = CreateValidConnected() with { LastRuntimeSensorObservationUtc = null };
        Assert.False(healthWithoutTime.IsValid());

        var timeWithoutHealth = CreateValidConnected() with { RuntimeSensorHealthy = null };
        Assert.False(timeWithoutHealth.IsValid());

        var vehicleIdWithoutTelemetryTime = CreateValidConnected() with { LastVehicleTelemetryUtc = null };
        Assert.False(vehicleIdWithoutTelemetryTime.IsValid());
    }
}
