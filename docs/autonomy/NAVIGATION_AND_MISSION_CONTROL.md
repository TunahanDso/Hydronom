# Navigation and mission control

- **One planner decides the way.** `ObstacleAwareGlobalPlanner` gives the direct way, the shortest way around, or an invalid plan with `TARGET_OCCUPIED:<id>` or `NO_ROUTE:<id>`. It keeps the side it chose. Behind a crossing obstacle is better than ahead of it.
- **Stop rule.** `ObstacleStopRule` limits the speed by the way left to contact. Emergency braking uses the vehicle's own reverse thrust, up to 1.5 m/s².
- **Unreachable target.** Without a way the vehicle waits, then the task is aborted with `TARGET_UNREACHABLE:<reason>` (`Planning:UnreachableAfterSeconds`, 10 s).
- **Commands.** `HoldMission`, `ResumeMission` and `ReturnHome`. A hold ends only by command. A vehicle that cannot stop refuses it and keeps its mission. A scenario-owned mission is not held. An emergency stop drops a held mission.
- **Home** is the first accepted position estimate.

## The 60 m wall

The Mavera and the MK1 needed 137 s and 141 s for a way that they can sail in 74 s and 89 s. The route was right. The causes were in the control:

1. **Too little moment.** Fixed gains were scaled by moment divided by thrust. That left a boat 0.7 Nm of the 4 Nm it has. `TurnModel.MomentNm` now takes the moment from inertia, drag and authority.
2. **Wrong thrust for a speed.** The feed-forward used the drag of one hull for all. It now uses the drag of the vehicle.
3. **A plan that slowed itself down.** The planner expected to keep the momentary speed. A slow corner made it plan a longer way, which slowed the vehicle again (39 plans for one crossing obstacle). It now remembers its pace for 10 s.

## Distance to obstacles

`Program.ObstacleClearance.cs` decides in every control step, from hull radius, speed, inertia, drag, moment, thrust and the way that the vehicle needs to stop:

- **Predicted turn.** `TurnModel` drives the turn ahead and gives its least distance. A turn that stays free goes on, otherwise the vehicle stops in front of the obstacle.
- **Reserve.** A vehicle that turns only by pushing starts a turn with 0.1 m or more. That is more than twice the largest measured error of the estimate, 0.042 m. The live estimate delivers no uncertainty, so the reserve is a constant.
- **No reverse thrust.** The vehicle sails only as fast as it can coast to a stop within the planning margin of 1.25 m (MK1: 0.92 m/s).
- **A waypoint beside an obstacle.** When such a vehicle has no room to turn behind the waypoint, `WaypointApproach` chooses the side to come from.
- **No room at all.** After 10 s at rest the task is aborted with `TARGET_UNREACHABLE:NO_TURNING_ROOM`.

Least distance between hull and obstacle for a target beside an obstacle, three seeds:

| Vehicle | Before | After |
|---|---|---|
| MK1 | 0.27–0.33 m, 62–65 s | 0.75–0.77 m, 48 s |
| Mavera | 0.67–0.69 m, 55.5 s | 1.06–1.08 m, 32 s |
| UGV | 0.88–0.90 m, 34.5 s | 1.11–1.13 m, 28.6 s |

The MK1 had passed an obstacle near its target with 0.04 m in an earlier measurement. `TurnBesideAnObstacle_KeepsItsDistance` asks for at least 0.6 m.

## Limits

An obstacle that appears late can be too close to miss. Measured with a wall across the way at cruise speed:

| Vehicle | Passes from | Stops without contact from | Contact at |
|---|---|---|---|
| Mavera | 1.49 m | – | 0.89 m |
| MK1 (no reverse thrust) | 3.04 m | 1.67 m | 1.21 m |
| UGV | 2.61 m | – | 1.88 m |

- The UGV needs that much because `SafetyLimiter` lets its force change by 40 N/s only. The limit is a safety rule and stays.
- After an abort the sailboat sails on. The simulation has a fixed sail angle, and the command chain has no channel for the sheet, so nothing can take its drive away.
- The estimate has no position uncertainty. With one, the reserve could follow it.

## Tests

`TurnAndHoldTests`, `SpeedControlTests`, `SailGuidanceTests` (Core) and `MovingObstacleSessionTests` (real Runtime and hydrust-host).

All eight vehicles before and after: `EIGHT_VEHICLE_CAMPAIGN.md`.
