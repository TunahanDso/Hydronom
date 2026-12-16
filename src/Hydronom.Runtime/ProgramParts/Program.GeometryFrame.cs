using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Runtime.Planning;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Runtime.World.Runtime;
using Microsoft.Extensions.Configuration;

partial class Program
{
    private static RuntimeScenarioGeometryAuthority CreateScenarioGeometryAuthority(
        IConfiguration config,
        RuntimeWorldModel runtimeWorldModel)
    {
        return new RuntimeScenarioGeometryAuthority(
            config,
            runtimeWorldModel);
    }

    private static RuntimeScenarioGeometrySnapshot UpdateScenarioGeometrySnapshot(
        RuntimeScenarioGeometryAuthority geometryAuthority,
        RuntimePlanningSnapshot planningSnapshot,
        RuntimeTaskSnapshot taskSnapshot,
        RuntimeWorldSnapshot worldSnapshot,
        VehicleState state,
        long tickIndex)
    {
        var referenceTarget = ResolveGeometryReferenceTarget(
            planningSnapshot, taskSnapshot.Task, state);

        return geometryAuthority
            .Update(state, referenceTarget, tickIndex, DateTime.UtcNow, worldSnapshot)
            .Sanitized() with
            {
                TaskRevision = taskSnapshot.Revision,
                PlanVersion = planningSnapshot.HasPlan ? planningSnapshot.Version : null
            };
    }
}