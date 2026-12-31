using System.Reflection;
using Hydronom.Core.Domain;

namespace Hydronom.PhysicsValidation;

/// <summary>
/// Invokes private Runtime physics helpers from the tree under test.
/// Program members are private, so the lab loads Hydronom.Runtime and uses reflection.
/// </summary>
public static class RuntimeProbe
{
    public static VehicleState ApplyEnvironmentPostStep(
        VehicleState state,
        bool surfaceWater,
        bool aerial)
    {
        var program = ProgramMarker.RuntimeAssembly.GetType("Program")
            ?? throw new InvalidOperationException("Hydronom.Runtime Program type was not found.");
        var physicsType = program.GetNestedType("PhysicsOptions", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Program.PhysicsOptions was not found.");
        var worldType = program.GetNestedType("WorldOptions", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Program.WorldOptions was not found.");

        object physics = Activator.CreateInstance(
            physicsType,
            13.5,
            new Vec3(1, 1, 1),
            Vec3.Zero,
            Vec3.Zero,
            Vec3.Zero,
            Vec3.Zero,
            50.0,
            720.0)!;
        object world = Activator.CreateInstance(
            worldType,
            "lab",
            "lab",
            0.0,
            -20.0,
            9.80665,
            Vec3.Zero,
            20.0,
            997.0,
            1.225)!;

        var method = program.GetMethod(
            "ApplyEnvironmentAwareSyntheticPhysicsPostStep",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("ApplyEnvironmentAwareSyntheticPhysicsPostStep was not found.");

        object? result = method.Invoke(null, new object[]
        {
            state, physics, world, false, 0L, surfaceWater, aerial
        });
        return result is VehicleState next
            ? next
            : throw new InvalidOperationException("Runtime post-step did not return VehicleState.");
    }

    public static SailRuntimeSource InspectSailRuntimeSource(string hydronomRoot)
    {
        string path = Path.Combine(hydronomRoot, "src", "Hydronom.Runtime", "ProgramParts", "Program.SilReserve.cs");
        if (!File.Exists(path))
            return new SailRuntimeSource(false, false, "Program.SilReserve.cs missing");

        string text = File.ReadAllText(path);
        int start = text.IndexOf("ApplySailEnvironment", StringComparison.Ordinal);
        if (start < 0)
            return new SailRuntimeSource(false, false, "ApplySailEnvironment missing");

        int end = text.IndexOf("ApplyEnvironmentalDisturbance", start, StringComparison.Ordinal);
        string body = end > start ? text[start..end] : text[start..];
        bool fromVehicleState = body.Contains("FromVehicleState", StringComparison.Ordinal);
        bool rawAngularVelocity = body.Contains("RigidBody6DofState", StringComparison.Ordinal)
            && body.Contains("AngularVelocity", StringComparison.Ordinal)
            && !fromVehicleState;
        string note = fromVehicleState
            ? "Source-derived: ApplySailEnvironment uses FromVehicleState."
            : rawAngularVelocity
                ? "Source-derived: ApplySailEnvironment constructs RigidBody6DofState with VehicleState.AngularVelocity (deg/s) and does not call FromVehicleState."
                : "Source-derived: sail state construction could not be classified.";
        return new SailRuntimeSource(fromVehicleState, rawAngularVelocity, note);
    }

    public static bool LiveGroundPathHasSlopeInput(string hydronomRoot)
    {
        string runtime = Path.Combine(hydronomRoot, "src", "Hydronom.Runtime");
        foreach (var file in Directory.EnumerateFiles(runtime, "*.cs", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            if (text.Contains("GroundVehicleDynamicsModel", StringComparison.Ordinal) ||
                text.Contains("TerrainHeightField", StringComparison.Ordinal) ||
                text.Contains("slopeRad", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool AerialFlightHasWindArgument(string hydronomRoot)
    {
        string path = Path.Combine(hydronomRoot, "src", "Hydronom.Core", "Domain", "AerialFlightPhysics.cs");
        if (!File.Exists(path))
            return false;
        string text = File.ReadAllText(path);
        int start = text.IndexOf("ApplyGravityAndAerodynamicDrag", StringComparison.Ordinal);
        if (start < 0)
            return false;
        int end = text.IndexOf('{', start);
        string signature = end > start ? text[start..end] : text[start..];
        return signature.Contains("wind", StringComparison.OrdinalIgnoreCase);
    }
}

public readonly record struct SailRuntimeSource(bool UsesFromVehicleState, bool PassesDegreeAngularVelocity, string Note);

// Assembly marker: Hydronom.Runtime is referenced so Program can be loaded.
internal static class ProgramMarker
{
    public static readonly System.Reflection.Assembly RuntimeAssembly = typeof(Hydronom.Runtime.Vehicles.VehicleProfilePhysicsResolver).Assembly;
}
