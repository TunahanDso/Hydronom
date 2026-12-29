using System;
using Hydronom.Core.Domain;

partial class Program
{
    /// <summary>
    /// External pose uygulanmadÃƒâ€Ã‚Â±Ãƒâ€Ã…Â¸Ãƒâ€Ã‚Â±nda runtime iÃƒÆ’Ã‚Â§ fizik simÃƒÆ’Ã‚Â¼lasyonunu yÃƒÆ’Ã‚Â¼rÃƒÆ’Ã‚Â¼tÃƒÆ’Ã‚Â¼r.
    ///
    /// AmaÃƒÆ’Ã‚Â§:
    /// - SensÃƒÆ’Ã‚Â¶r/pose gelmediÃƒâ€Ã…Â¸i durumda karar/rota testlerini sÃƒÆ’Ã‚Â¼rdÃƒÆ’Ã‚Â¼rebilmek.
    /// - ActuatorManager'Ãƒâ€Ã‚Â±n ÃƒÆ’Ã‚Â¼rettiÃƒâ€Ã…Â¸i body-frame force/torque deÃƒâ€Ã…Â¸erleriyle VehicleState'i ilerletmek.
    /// - V1 environment-aware post process ile su yÃƒÆ’Ã‚Â¼zeyi/taban sÃƒâ€Ã‚Â±nÃƒâ€Ã‚Â±rlarÃƒâ€Ã‚Â±nÃƒâ€Ã‚Â± korumak.
    ///
    /// Not:
    /// - forceBody gÃƒÆ’Ã‚Â¶vde frame'indedir.
    /// - VehicleState lineer tarafta dÃƒÆ’Ã‚Â¼nya frame kuvvet beklediÃƒâ€Ã…Â¸i iÃƒÆ’Ã‚Â§in forceBody dÃƒÆ’Ã‚Â¼nya frame'e ÃƒÆ’Ã‚Â§evrilir.
    /// - torqueBody gÃƒÆ’Ã‚Â¶vde frame olarak korunur.
    /// </summary>
    private static VehicleState IntegrateSyntheticStateIfNeeded(
        VehicleState state,
        Vec3 forceBody,
        Vec3 torqueBody,
        double dtMeasured,
        PhysicsOptions physics,
        WorldOptions world,
        RuntimeOptions runtime,
        bool externalApplied,
        ref LoopRuntimeState loopState,
        out bool syntheticIntegrated,
        bool isSurfaceWaterMedium = false,
        bool isAerialMedium = false) =>
        IntegrateSyntheticStateIfNeeded(
            state, forceBody, torqueBody, dtMeasured, physics, world, runtime, externalApplied,
            ref loopState, out syntheticIntegrated, out _, isSurfaceWaterMedium, isAerialMedium);

    private static VehicleState IntegrateSyntheticStateIfNeeded(
        VehicleState state,
        Vec3 forceBody,
        Vec3 torqueBody,
        double dtMeasured,
        PhysicsOptions physics,
        WorldOptions world,
        RuntimeOptions runtime,
        bool externalApplied,
        ref LoopRuntimeState loopState,
        out bool syntheticIntegrated,
        out VehicleState.MarineIntegrationDiagnostics integrationDiagnostics,
        bool isSurfaceWaterMedium = false,
        bool isAerialMedium = false)
    {
        integrationDiagnostics = default;
        syntheticIntegrated =
            runtime.SimMode &&
            runtime.UseSyntheticStateWhenNoExternal &&
            !externalApplied;

        if (!syntheticIntegrated)
            return state;

        if (!loopState.LoggedSyntheticStateNotice)
        {
            Console.WriteLine("[STATE] Synthetic state integration aktif (karar/rota testi için iç fizik yürütülüyor).");
            Console.WriteLine("[ENV-PHYS] VP9A WorldModel sampling aktif (environment resolver + config-backed surface/floor clamp).");
            loopState.LoggedSyntheticStateNotice = true;
        }

        // Do not allow invalid model inputs to be silently repaired by the integrator.
        var loadedState = state with { LinearForce = forceBody, AngularTorque = torqueBody };
        if (!state.IsFinite || !loadedState.IsFinite || !double.IsFinite(dtMeasured) || dtMeasured <= 0)
            throw new InvalidOperationException("Invalid synthetic physics input.");

        // For buoyant surface-water vessels without hydrostatic roll/pitch restoring in IntegrateMarine,
        // project heave/roll/pitch thruster offset torques onto the waterplane so surface hulls stay afloat.
        var effectiveForceBody = isSurfaceWaterMedium
            ? new Vec3(forceBody.X, forceBody.Y, 0.0)
            : forceBody;
        var effectiveTorqueBody = isSurfaceWaterMedium
            ? new Vec3(0.0, 0.0, torqueBody.Z)
            : torqueBody;

        var withForces = state.ClearForces();
        withForces = withForces with
        {
            LinearForce = state.Orientation.BodyToWorld(effectiveForceBody),
            AngularTorque = effectiveTorqueBody
        };

        var integrated = withForces.IntegrateMarine(
            dt: dtMeasured,
            mass: physics.MassKg,
            inertia: physics.Inertia,
            linearDragBody: physics.LinearDragBody,
            quadraticDragBody: physics.QuadraticDragBody,
            angularLinearDragBody: physics.AngularLinearDragBody,
            angularQuadraticDragBody: physics.AngularQuadraticDragBody,
            diagnostics: out integrationDiagnostics,
            maxLinearSpeed: physics.MaxSyntheticLinearSpeed,
            maxAngularSpeedDeg: physics.MaxSyntheticAngularSpeedDeg
        );

        return ApplyEnvironmentAwareSyntheticPhysicsPostStep(
            integrated,
            physics,
            world,
            runtime.LogVerbose,
            loopState.TickIndex,
            isSurfaceWaterMedium,
            isAerialMedium);
    }
}