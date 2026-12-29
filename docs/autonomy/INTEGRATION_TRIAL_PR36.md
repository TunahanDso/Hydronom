# Integration trial with the simulation physics branch

`development/simulation-engine-p04` at `bb94d40c` (PR 36) was merged into a temporary worktree of `development/autonomy-core-p04` at `dcb9b92e`. Nothing of it was committed or pushed, and neither branch was changed.

## Conflicts

Four files changed on both sides. Git merged three of them: `AerialFlightPhysics.cs`, `RuntimeAutonomyHost.cs` and `Program.cs`.

One conflict was left, in `Program.SilReserve.cs` at `ApplySailEnvironment`. This branch moved the reading of the simulated wind into `ReadSimulatedWindNorthMps`, and PR 36 gave the method the new output `sailEvaluation`.
Both belong in the result: keep `ReadSimulatedWindNorthMps`, and use the signature of PR 36 below it. The body merges by itself.

## One failure that neither branch has alone

`Profile_MaveraShadow_AllocationAndGcBreakdown` allows 400 KiB per tick and got 451. This branch alone used 388. PR 36 adds a `RigidBodyStepDiagnostics` with four stage wrenches to every integration step, and the twin forecasts hundreds of steps per decision.
The limit was not raised. The mission gate worked out the static capabilities of the same profile in every decision; it now does that once per profile (`PlatformCapabilityEvaluator.EvaluateStatic`). Merged, the test now gets 343 to 352 KiB; this branch alone gets 285.

Suggestion for PR 36: `StepStateOnly` throws the diagnostics away, so it need not create them.

## Behaviour

With that change, the merged code builds without warnings and passes every .NET suite, including the 39 tests that PR 36 adds to the Runtime and Simulation suites. The 32 smoke projects passed too, before the change was copied over.
The campaign of eight vehicles and three seeds gives the same 66 results on both sides: status, duration, energy, collisions and replans.

- **UUV drag.** PR 36 raises the drag in `physical.json` (surge 4.8 → 8.0, heave 3.2 → 14.0). The motion stays the same, because `hydrodynamics.json` already held the higher values and overrides `physical.json`. The same goes for `buoyancy.json`. PR 36 only removes the contradiction.
- **Thruster sides.** PR 36 corrects y to point left for MK1, UUV and Mini ROV. Left and right thrusters swap their places in the profile, so the vehicle moves the same.

## Not tested

The new sensor faults of PR 36 together with the planner and the twin of this branch. That needs a campaign of its own after the merge.
