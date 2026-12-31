# Motion with faulty drives, landing and evidence (P09)

Simulation only. Nothing here opens a motor output, and no rule names a vehicle: all of it follows from the drives, the hull, the medium and the sensors of the profile.

## What a boat with two drives astern can do

`LevelAuthority` gives the answer before any control is asked. With both drives (32 N ahead, 18 N astern, 0.26 m from the middle):

| Drives | Force ahead | Moment without force | Straight course, turn on the spot |
|---|---|---|---|
| both | 64 N | 9.4 Nm | yes |
| one at 50 % | 32 N straight | 4.7 Nm | yes, slower |
| one dead | 32 N, always with 8.3 Nm | **0** | **no** |

With one drive, force and moment are one number and not two. The hull can only turn while it pushes, so it moves in arcs or in pulses. From rest it reaches a circle of
2–3 m in 5 s, 2.4–4.3 m in 10 s and 3.6–5.3 m in 20 s. That is the limit of the hull. The control does not promise more.

**When a collision can no longer be avoided.** For the collision of P08 (`energy-actuator-s4`) the best thrust was searched from the true state of the record at each
moment. With one drive the clearance that could still be reached was 6.1 m at 30 s, 1.3 m at 10 s, 0.0 m at 5 s and below zero from 4 s before the contact. With both
drives it stayed above 6 m until 4 s. The boat had seen the other one 19 s before: the collision could be avoided, and the control of P08 did not.

## The chain

1. **Health** (`ActuatorHealthEstimator`). It compares the ordered thrust with the measured acceleration and turn, by the equations of the hull, and estimates the share
   that each drive gives, a jammed thrust, and the force of wind and current. It gets the own estimate and the own orders, never the truth. Time without a measured
   speed, or with a jump of it, is left out.
2. **Contract.** The shares go to HydRust behind the health mask of the message `ActuatorHealth`, one byte per channel. An older sender leaves them out and nothing changes.
3. **Allocation** (HydRust). It divides by the share, so the wanted force is kept as long as the drive has it. If not all fits, turning comes before force ahead. Only
   axes count on which the drives can push both ways: the pitch that all of them give together is no steering.
4. **Usual control**, as long as `CanSteer` holds.
5. **`DegradedMotionPlanner`**, when it does not hold or a drive is jammed. Every 0.5 s it searches thrust sequences over 16 s with the equations of the hull, first away
   from everything near, then near its place. What wind and current do after that is followed for 150 s towards fixed obstacles and for 45 s towards boats. It knows how
   fast the limiter lets thrust change. The same state gives the same plan. With one drive the force ahead is bound to a turn, and while the hull drifts its heading
   moves that drift by up to about 16 degrees: each way is judged by the drift of the heading at its end, not by the drift of now.
6. **Way back.** A dead drive gets a trial order of 2.5 s now and then, never with something near. If the motion answers, the drive is used again.

A task that the hull cannot do any more is refused with its reason. The abort goes home if the way and the energy allow it; otherwise the boat drifts under control and
keeps clear.

### Known limits

- A loss below about 20 % is within what the drag of a profile leaves open and is not reported.
- For the first seconds after a fault nobody on board knows of it: 2.5 to 16 s in the matrix.
- The energy account charges the thrust that the vehicle believes to give. The extra power of a jammed or weak drive is not modelled and not invented.

## Landing

`Landing` is one procedure for every aircraft: way to the pad, a cone down to a gate at 4 m, a steady stay there, a flare, the touchdown. If place or speed does not fit,
it climbs and tries again while the battery allows it. The wind is held against by the estimate of the drift. It uses no link, so a lost radio changes nothing.
While no place is measured the descent waits. When the satellites return, the first new place is accepted if the aircraft can have drifted there: up to 10 m/s for the
time without a measurement. A jump while the place is measured is refused as before, and a refused place no longer takes height and attitude with it.

With satellites that measure 2.5 m wrong the aircraft lands up to 4.55 m from the middle of a pad of 5 m radius. That is inside, with little to spare: nothing on board
sees the pad, so the error of the place is the error of the landing.

There is no second landing place. The scenario has one charted dry surface that is known to be free, and the vehicle has no sensor that could prove another one.

## Without a place, and at rest

A boat with a compass only has no acceptable estimate at all while the satellites are gone: it stops its drives and drifts, because nothing on board could tell where it
goes. Its first new place is accepted by the rule above, where the time in which no estimate came through counts as time without a measurement. Before, the place was
refused as a jump for good and the boat drifted 1.2 km. A diver whose log has lost the ground for 20 s comes up, for the only thing that can tell it its place is there.

A vehicle has arrived when it stays four seconds inside its circle and its drives have not been told to move it. A vehicle without a task keeps its place: the order to
stay ends after ten minutes like every order and is given again. Who has been sent home stays there and gets no new waiting place, and nobody waits for a second look
over the areas when no boat is left that could check what it finds.

## Not seen is not absent

`AbsenceEvidence` keeps, for each target, the cells in which the object may be, by the uncertainty of the target and of the own place. Each look takes from a cell what
such a look would have found there in the sight that was measured. "Nothing there" needs enough looks at nearly all cells. What was not seen is searched next; if
time or energy ends first, the answer stays open and the mission says "partly". A mark that returns in look after look is a question for the boat however poor its
picture is. The referee reads the truth. The vehicles never do: the count of truth reads stands in each record and is zero.

## Order and energy

`TourPlanner` compares whole orders of the known marks: how many can be done, when the vehicle is home, how late the results come, the energy with its reserve, and the
marks that still wait for their confirmation. It plans again at each new mark, refusal and result. The vehicles forecast the way home by the power that they measured
for that direction and the usual speed over all ways so far, not the speed of the last two minutes, which a few short legs make look slow. A task that would leave less
than the reserve is refused; the reserve and the margin for the uncertainty of the power are the same as before.

The station learns from the reports how long an inspection takes. A whole tour is planned with the usual time and a tenth more, a single task is judged with the longest
time seen and a quarter more, and before two reports the first guess holds. The diver may wait for a check that is under way close by, at most 200 s, if the tour then
does more work or ends at least 120 s earlier.

## Commands

```powershell
Hydronom.FleetSim campaign drive-faults --runtime <Hydronom.Runtime.dll> --hydrust <hydrust-host.exe> --out <folder>
Hydronom.FleetSim campaign landings     --runtime ... --hydrust ... --out <folder>
Hydronom.FleetSim campaign missions     --seeds 1,2,3,4,5 --runtime ... --hydrust ... --out <folder>
Hydronom.FleetSim trace <record> --vehicle <id> --at <seconds>
```
