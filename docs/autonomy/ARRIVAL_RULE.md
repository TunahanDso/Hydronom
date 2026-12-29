# Arrival rule

One rule decides when a mission point is reached. It lives in `ArrivalRule` (`src/Hydronom.Core/Modules/Tasking/ArrivalRule.cs`).
The task manager of the Runtime applies it on every path: normal Runtime, SIL route (Studio), SIL session, long mission and twin runs.
The SIL runners hand over targets and tolerances. They do not judge arrival themselves.

## Kinds

| Kind | Used for | Condition |
|---|---|---|
| Fly-through | Every route point that another waypoint follows | The way since the last check came within the tolerance. Any speed |
| Arrive | The last point of a task, and every vertical leg | Within the tolerance and slow enough |
| Hold position | A point with a hold time | Arrive, then stay within the tolerance for that time without a break |

The mission is complete when its last task is complete. A vertical leg is always an arrival, even in the middle of a mission.

## Tolerance

- It is the acceptance radius of the task, exactly as given. If the mission gives none, it is 0.75 m (`Task:ArriveThresholdM`).
- Speed does not widen it, and no lower bound applies.
- A second, vertical tolerance (`Spatial.DepthToleranceM`) is optional.

## Which axes count

- A depth or heading task: the height alone. A heading task also needs the heading within 10°.
- A vehicle without vertical control: the plane alone. If its mission asks for a height, the observability gate refuses the mission.
- Every other task: the distance in space.

## Slow enough

The limit is `tolerance / 1.5 s`, but at least 0.1 m/s and at most 0.5 m/s. With 0.75 m it is 0.5 m/s.
At that speed the vehicle needs at least 1.5 s to leave the tolerance, which is enough for the controller to hold it.

There is no limit for:

- a vehicle that only the wind drives, because it cannot stop,
- a task whose completion an external owner decides (scenario objectives).

## State that the rule uses

It uses the accepted estimate, never the simulation truth. The SIL session also reports `refereeArrivalErrorM`: the true distance at
completion. It is output only and decides nothing. Hold times run on the clock of the Runtime, so they are simulated seconds in SIL.

## After the end

A vehicle that only its rotors keep in the air does not lose its command when its mission ends, is cleared or is aborted. The Runtime then holds
its height (`RuntimeStandbyHeightHold`) until a new task or a disarm. The mission report stays the one of the ended mission.

## Tests

- `ArrivalRuleTests` (Core): kinds, tolerances, speed limit, axes, hold.
- `TaskTransitionContinuityTests` (Runtime): no loss of command between tasks, standby height hold.
- `AerialHeightControlTests` (Core): a climb ends without overshoot, and a vehicle at its target keeps a plan.
- `ProcessEndToEndTests.StudioWaypointTolerance_ReachesTheTaskAuthority`: exact tolerance through the real Runtime process.
- `ProcessEndToEndTests.Vtol_VerticalLegs_EndAtRestAndTheVehicleStaysThere`: the negative test for early completion in a climb.
