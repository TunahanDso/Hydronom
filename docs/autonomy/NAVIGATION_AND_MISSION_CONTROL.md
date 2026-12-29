# Navigation and mission control

- **One planner decides the way.** `ObstacleAwareGlobalPlanner` gives the direct way, the shortest way around, or an invalid plan with `TARGET_OCCUPIED:<id>` or `NO_ROUTE:<id>`. It keeps the side it chose. Behind a crossing obstacle is better than ahead of it.
- **Stop rule.** `ObstacleStopRule` limits the speed by the way left to contact. Emergency braking uses the vehicle's own reverse thrust, up to 1.5 m/s².
- **Unreachable target.** Without a way the vehicle waits, then the task is aborted with `TARGET_UNREACHABLE:<reason>` (`Planning:UnreachableAfterSeconds`, 10 s).
- **Commands.** `HoldMission`, `ResumeMission` and `ReturnHome`. A hold ends only by command. A vehicle that cannot stop refuses it and keeps its mission. A scenario-owned mission is not held. An emergency stop drops a held mission.
- **Home** is the first accepted position estimate.

Known limits: the Mavera and MK1 need more than 90 s to go around a 60 m wall. The MK1 has no reverse thrust and passed an obstacle near its target with 0.04 m hull clearance.
