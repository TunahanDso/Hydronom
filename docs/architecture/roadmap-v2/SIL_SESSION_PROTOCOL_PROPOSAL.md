# Proposal: interactive `--sil-session` for Studio

Status: **proposal, not implemented.** Owner of the production code is the autonomy work area. Studio changed nothing in `Program.SilSession.cs`.
Read at Studio commit `96a8187b`.

## What Studio can use today

`--sil-session <config.json>` computes a complete mission as a batch: one JSON line per 50 ms tick on standard output, a closing `mission_summary`, logs on standard error. Studio starts it, follows it, ends it by ending its own processes, and replays the trace. It proves process separation from the output.

## What is missing

### 1. Control

| Request | Answer | Rule |
|---|---|---|
| `{"cmd":"pause"}` | `{"recordType":"session_state","state":"Paused","tick":n}` | Between two ticks. Simulated time does not move. HydroLink heartbeat goes on, or the session says that it is suspended |
| `{"cmd":"resume"}` | `… "Running"` | |
| `{"cmd":"step","ticks":1}` | the tick records, then `… "Paused"` | Exactly that many ticks |
| `{"cmd":"stop"}` | `mission_summary` with `terminalStatus: "OperatorStopped"` | Neutral command to hydrust-host first |

Commands come on standard input, one JSON object per line. An unknown command is answered with an error record and changes nothing. End of input means the same as today: go on as a batch. `SilSession:Interactive=true` in the configuration turns the mode on, so nothing changes for existing callers. Commands must not enter the decision path or the random sequence: a paused and resumed session has to give the same trace as an uninterrupted one. That is the acceptance test.

### 2. First record

`{"recordType":"session_header","schema":"hydronom.silsession.v2", …}` with Runtime version, hydrust-host version and HydroLink version, seed, tick length, profile hash and start pose. `hydrust-host --version` ends with code 2 today, so Studio identifies the file by its SHA-256.

### 3. Fields that a tick does not have

| Field | Used by |
|---|---|
| True roll and pitch, angular velocity (body, rad/s) | 3D pose, attitude charts, depth and aerial vehicles |
| Active waypoint index, task phase and reason, distance to the waypoint | Mission progress, inspector |
| Output of every actuator: ID, normalised command, force, health | Force layer |
| Wrench: requested, after limits, achieved, residual, saturated axes | Force layer, inspector |
| Sensor samples: sensor ID, measurement time, frame, value, validity | Sensor layer. Only what was measured |
| Twin state at its own time with covariance | Twin comparison |
| Forecast: `createdAtSec`, `targetSec`, state, covariance, model ID | Forecast layer. Studio compares it with the record of `targetSec`, never earlier |
| Decision candidates: ID, score, chosen, reason of refusal; gate result | Inspector |
| `correlationId` through observation, estimate, decision, command, HydroLink frame and output | Inspector |

A value that does not exist must be left out or `null`. Zero is a measurement.

### 4. Non-finite numbers

`estX` and the other estimate fields are `double.NaN` while there is no estimate. `System.Text.Json` refuses NaN unless a special option is set, and other JSON readers refuse it always. `null` avoids both.

### 5. Arrival

The session judges arrival by the true position (1.5 m, 0.75 m vertically), `--sil-route` by the task manager and the estimate. The same mission therefore has different end times in the two modes. The closing record should name the rule (`arrivalBasis`), so that nobody compares them by accident.
