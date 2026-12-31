# Independent mission evaluation

Findings ORION-002, XO-002, HYDRA-001, HYDRA-002 and ARGUS-001 of the engineering review board (`review/engineering-board-v1`, b9842ca2) were right for this
operation: the result class of a run was the word of the operation itself. A place that was missed or called something else stood in the summary and changed nothing.

## Two verdicts, never mixed

| Field | Who says it | What it uses |
|---|---|---|
| `OperationOutcome`, `Evaluation.Declared` | the station | messages and task reports |
| `TerminalStatus`, `Evaluation.Result` | `MissionEvaluator` | the record of the run, the truth of the scenario, the criteria of the manifest |

`FalseCompletion` is true when the station claims `MissionCompleted` and the evaluator does not confirm it.
`MissionEvaluator` is a pure function over `RunEvidence`, and `RunEvidence` is read from `summary.json` and `frames.jsonl`. A running mission and an old record go
the same way: `Hydronom.FleetSim evaluate <folder>`.
Core, Runtime, GroundStation, AI and Contracts may not name the scenario truth or the evaluator (`IndependentEvaluationTests`).

## Criteria

They stand in `Scenarios/operation_blue_horizon_v1.json` under `Acceptance`, and each run writes them with the hash of the scenario to `manifest.json` before its first step.
All of them must hold for `MissionCompleted`:

- every present place found and judged correctly, the kind of the object included; none missed, wrong, unresolved, double or invented
- each reported position within 5 m of the true one
- at least three objects handled by all three vehicles
- no collision and no grounding; since version 2 of the evaluator a fall and a touchdown faster than 2.56 m/s are collisions, one faster than 2.13 m/s is reported as a hard landing
- Mavera at the dock, Derun at the surface in the recovery area, Demirağ on the pad, each by its **true** state and slow enough to stay
- each vehicle above its energy reserve
- 1800 to 3600 simulated seconds, and no task with two owners

A failed criterion gives `MissionPartiallyCompleted`; contact, timeout, an empty battery, a lost process and an invalid experiment have classes of their own.
`MissionFailed` means that the operation ended with nothing right and not everybody home; `SafeAbort` the same with everybody home.
A record without a needed field is `NOT_EVALUABLE`. Nothing is guessed.

## Arrival by kind of task

| Kind | On board (estimate) | Evaluator (truth) |
|---|---|---|
| Pass-through | `ArrivalKind.FlyThrough`: inside the tolerance, any speed | radius of the work area |
| Stop | `ArrivalKind.Arrive`: inside the tolerance and slower than tolerance / 1.5 s | – |
| Hold | `Settle("Hold")`, then the post is kept after the task, also after giving way | 8 m, 0.5 m/s |
| Surface | `Settle("Surface")`: at the meeting point, at the surface, below 0.4 m/s | 10 m, 0.5 m deep, 0.5 m/s |
| Landing | `Settle("Landing")`: on the ground, 3.5 m, 0.2 m/s; beside the pad it takes off again | 5 m, 0.5 m, 0.2 m/s |
| Return | `Settle("Return")`: 4 m, 0.4 m/s | 5 m, 0.5 m/s |

On board, Hold, Surface, Landing and Return also need rest: less than 0.8 m of way in four seconds (`Rests`). The second campaign had shown a boat that reported
its arrival while it crept to the dock.

## Truth and estimate apart

`TruthAndEstimateApartTests` lets the satellite receiver be wrong by 6 m without its knowledge. The task ends where the estimate is while the hull never comes
nearer than 3.5 m to the target; a hull on the target completes nothing; the plan starts at the estimate and the geometry guard reacts to an obstacle beside the
estimate and not to one beside the hull. `EvaluationTests` has the other half: a vehicle that is sure to be home while its hull is not fails the mission.

## What the correction showed

Campaign 1 (cf6aa1f7) was stopped after 30 of 75 runs, because it could not count as acceptance any more. Its records stay as they are. Evaluated again:
21 of them had declared `MissionCompleted`; the evaluator confirms 2. Five runs had a collision of Mavera with the trawler.
