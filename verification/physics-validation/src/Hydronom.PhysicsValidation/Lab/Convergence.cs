using Hydronom.Core.Domain;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;

namespace Hydronom.PhysicsValidation;

public static class Convergence
{
    public static readonly double[] TimeSteps = { 0.04, 0.02, 0.01, 0.005 };

    public static IReadOnlyList<ConvergenceSample> Run(LabContext ctx)
    {
        var rows = new List<ConvergenceSample>();
        rows.AddRange(LiveConstantForce(ctx));
        rows.AddRange(LibraryFreeFall(ctx));
        rows.AddRange(LiveLinearDrag(ctx));
        rows.AddRange(LibraryLinearDrag(ctx));
        return rows;
    }

    private static IEnumerable<ConvergenceSample> LiveConstantForce(LabContext ctx)
    {
        const double F = 18.0, m = 13.5, T = 1.0;
        double xRef = AnalyticReferences.ConstantForcePosition(F, m, T);
        double? prev = null;
        foreach (double dt in TimeSteps)
        {
            var state = ExperimentFactory.Rest(-1);
            int n = (int)Math.Round(T / dt);
            for (int i = 0; i < n; i++)
                state = PlantAdapters.IntegrateMarine(state, ctx.Derun, new Vec3(F, 0, 0), Vec3.Zero, dt, zeroDrag: true, maxSpeed: 50);
            double err = Math.Abs(state.Position.X - xRef);
            double? order = prev is double p ? AnalyticReferences.ObservedOrder(p, err) : null;
            yield return new ConvergenceSample("E14-LIVE-CF", ExperimentFactory.Label(PlantKind.LiveCoreIntegrator), dt, err, order, ctx.Commit);
            prev = err;
        }
    }

    private static IEnumerable<ConvergenceSample> LibraryFreeFall(LabContext ctx)
    {
        const double T = 1.0, z0 = 10.0;
        double zRef = AnalyticReferences.FreeFallPosition(T, z0);
        double? prev = null;
        foreach (double dt in TimeSteps)
        {
            var engine = PlantAdapters.CreateLibraryEngine(ctx.Quad, new GravityDynamicsModel(), dt,
                new RigidBody6DofState(new Vec3(0, 0, z0), Orientation.Zero, Vec3.Zero, Vec3.Zero));
            int n = (int)Math.Round(T / dt);
            for (int i = 0; i < n; i++)
                engine.StepStateOnly();
            double err = Math.Abs(engine.CurrentState.PositionWorldM.Z - zRef);
            double? order = prev is double p && err > 0 && p > 0 ? AnalyticReferences.ObservedOrder(p, err) : null;
            yield return new ConvergenceSample("E03-LIB-FF", ExperimentFactory.Label(PlantKind.SimulationLibrary), dt, err, order, ctx.Commit);
            prev = err;
        }
    }

    private static IEnumerable<ConvergenceSample> LiveLinearDrag(LabContext ctx)
    {
        const double m = 13.5, c = 8.0, v0 = 1.0, T = 2.0;
        double vRef = AnalyticReferences.LinearDragVelocity(T, m, c, 0.0, v0);
        double? prev = null;
        foreach (double dt in TimeSteps)
        {
            var state = ExperimentFactory.Rest(-1, vel: new Vec3(v0, 0, 0));
            int n = (int)Math.Round(T / dt);
            for (int i = 0; i < n; i++)
            {
                var loaded = state.ClearForces();
                state = loaded.IntegrateMarine(dt, m, new Vec3(1, 1, 1), new Vec3(c, 0, 0), Vec3.Zero, Vec3.Zero, Vec3.Zero, 50, 720);
            }
            double err = Math.Abs(state.LinearVelocity.X - vRef);
            double? order = prev is double p && err > 0 && p > 0 ? AnalyticReferences.ObservedOrder(p, err) : null;
            yield return new ConvergenceSample("E05-LIVE-LD", ExperimentFactory.Label(PlantKind.LiveCoreIntegrator), dt, err, order, ctx.Commit);
            prev = err;
        }
    }

    private static IEnumerable<ConvergenceSample> LibraryLinearDrag(LabContext ctx)
    {
        const double m = 13.5, c = 8.0, v0 = 1.0, T = 2.0;
        double vRef = AnalyticReferences.LinearDragVelocity(T, m, c, 0.0, v0);
        double? prev = null;
        var damp = new LinearDampingDynamicsModel(new Vec3(c, 0, 0));
        foreach (double dt in TimeSteps)
        {
            var engine = PlantAdapters.CreateLibraryEngine(ctx.Derun, damp, dt,
                new RigidBody6DofState(new Vec3(0, 0, -1), Orientation.Zero, new Vec3(v0, 0, 0), Vec3.Zero));
            int n = (int)Math.Round(T / dt);
            for (int i = 0; i < n; i++)
                engine.StepStateOnly();
            double err = Math.Abs(engine.CurrentState.LinearVelocityWorldMps.X - vRef);
            double? order = prev is double p && err > 0 && p > 0 ? AnalyticReferences.ObservedOrder(p, err) : null;
            yield return new ConvergenceSample("E05-LIB-LD", ExperimentFactory.Label(PlantKind.SimulationLibrary), dt, err, order, ctx.Commit);
            prev = err;
        }
    }
}
