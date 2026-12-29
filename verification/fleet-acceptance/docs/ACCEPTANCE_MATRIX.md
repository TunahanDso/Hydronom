# Independent Blue Horizon acceptance matrix

The matrix is produced by the lab, not by FleetSim. Columns:

| Field | Meaning |
|---|---|
| IndependentStatus | Passed, Failed or Blocked after the lab reads the records |
| Station / FleetSim claim | Recorded, never used as the gate |
| FalseCompletion | Station or FleetSim claimed MissionCompleted and the independent judge did not |

Process-level restart of a crashed Runtime is not offered by the current FleetSim interface. Communication reconnect after `RfOutage` is the existing hook used by cases 10–12. If a case cannot be exercised without a production change, the case is marked Blocked with the missing hook.

See `results/pilot/` for the short pilot output of this package.
