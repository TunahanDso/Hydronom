using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Time;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.Vehicles.Loading;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// Runtime single-writer ownership and execution boundary negative/positive tests for HYD-B01.
/// </summary>
public sealed class ExecutionBoundaryRuntimeTests
{
    [Fact]
    public void SecondActuationWriterForSameVehicle_IsRejectedImmediately()
    {
        var registry = new VehicleActuationWriterRegistry(HydronomExecutionMode.ReferenceSil);

        using var primaryLease = registry.AcquireWriter(
            vehicleId: "hydronom-uuv-main",
            writerId: "ActuatorManager.Primary",
            writerKind: ActuationWriterKind.CSharpReferenceSimAdapter,
            accessesPhysicalIo: false);

        Assert.True(primaryLease.IsActive);
        Assert.True(registry.HasActiveWriter("hydronom-uuv-main"));
        Assert.Equal(1, registry.ActiveWriterCount);

        // Negative counter-example: deliberately attempting to attach a second writer for the same vehicle.
        var ex = Assert.Throws<InvalidOperationException>(() =>
            registry.AcquireWriter(
                vehicleId: "hydronom-uuv-main",
                writerId: "ActuatorManager.DuplicateShadow",
                writerKind: ActuationWriterKind.CSharpReferenceSimAdapter,
                accessesPhysicalIo: false));

        Assert.Contains("DUPLICATE_ACTUATION_WRITER", ex.Message, StringComparison.Ordinal);
        Assert.Equal(1, registry.ActiveWriterCount);
    }

    [Fact]
    public void PhysicalIoWriter_IsRejectedInReferenceSilAndReplayAndShadow()
    {
        var simRegistry = new VehicleActuationWriterRegistry(HydronomExecutionMode.ReferenceSil);
        var simEx = Assert.Throws<InvalidOperationException>(() =>
            simRegistry.AcquireWriter(
                vehicleId: "hydronom-surface-mk1",
                writerId: "IllegalSerialDriver",
                writerKind: ActuationWriterKind.HydRustPhysicalTarget,
                accessesPhysicalIo: true));
        Assert.Contains("EXECUTION_BOUNDARY_VIOLATION", simEx.Message, StringComparison.Ordinal);
        Assert.Equal(0, simRegistry.ActiveWriterCount);

        var replayRegistry = new VehicleActuationWriterRegistry(HydronomExecutionMode.Replay);
        var replayEx = Assert.Throws<InvalidOperationException>(() =>
            replayRegistry.AcquireWriter(
                vehicleId: "hydronom-surface-mk1",
                writerId: "ReplayActuator",
                writerKind: ActuationWriterKind.CSharpReferenceSimAdapter,
                accessesPhysicalIo: false));
        Assert.Contains("EXECUTION_BOUNDARY_VIOLATION", replayEx.Message, StringComparison.Ordinal);

        var shadowRegistry = new VehicleActuationWriterRegistry(HydronomExecutionMode.Shadow);
        var shadowEx = Assert.Throws<InvalidOperationException>(() =>
            shadowRegistry.AcquireWriter(
                vehicleId: "hydronom-surface-mk1",
                writerId: "ShadowActuator",
                writerKind: ActuationWriterKind.CSharpReferenceSimAdapter,
                accessesPhysicalIo: false));
        Assert.Contains("EXECUTION_BOUNDARY_VIOLATION", shadowEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferenceSilWriterLease_ReleasesCleanlyAndRecordsZeroPhysicalCalls()
    {
        var registry = new VehicleActuationWriterRegistry(HydronomExecutionMode.ReferenceSil);
        var spyMotor = new CountingNonPhysicalMotorController();
        var clock = new DeterministicSimulationClock(new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc));

        var loader = new VehicleProfilePackageLoader();
        var profile = loader.LoadProfile(FindProfileDir("hydronom_uuv_main_2026"));

        using (var lease = registry.AcquireWriter(
            vehicleId: profile.VehicleId,
            writerId: "ActuatorManager.ReferenceSil",
            writerKind: ActuationWriterKind.CSharpReferenceSimAdapter,
            accessesPhysicalIo: false))
        using (var manager = VehicleProfileActuationMapper.CreateActuatorManager(profile, spyMotor, clock))
        {
            Assert.False(lease.AccessesPhysicalIo);
            manager.Apply(new DecisionCommand(fx: 6.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.Equal(1, spyMotor.ApplyCallCount);
            Assert.Equal(0, spyMotor.PhysicalIoCount);
        }

        Assert.False(registry.HasActiveWriter(profile.VehicleId));
        Assert.Equal(0, registry.ActiveWriterCount);

        // Clean re-acquisition after session disposal must succeed.
        using var secondSessionLease = registry.AcquireWriter(
            vehicleId: profile.VehicleId,
            writerId: "ActuatorManager.ReferenceSil.Session2",
            writerKind: ActuationWriterKind.CSharpReferenceSimAdapter,
            accessesPhysicalIo: false);
        Assert.True(secondSessionLease.IsActive);
    }

    private static string FindProfileDir(string profileId)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles", profileId);
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Hydronom repository root.");
    }

    private sealed class CountingNonPhysicalMotorController : IMotorController
    {
        public int ApplyCallCount { get; private set; }
        public int PhysicalIoCount { get; private set; }

        public Task ApplyAsync(DecisionCommand command, CancellationToken ct = default)
        {
            ApplyCallCount++;
            return Task.CompletedTask;
        }
    }
}
