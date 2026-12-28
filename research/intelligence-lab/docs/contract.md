# Offline evidence contract

Inspected upstream 503438b6c73c386579fb2b11fc0c68139209f3ba. AC20 CSV and cells[] are emitted by
tests/Hydronom.Autonomy.AcceptanceTests/AutonomousCommissioningAc15To20AcceptanceTests.cs.
CSV model_hash is a prefix, not a unique model identifier. Do not concatenate both exports.
Program.SilSession.cs emits tick objects and a mission_summary. LongMissionAdaptivePerformanceTests
reads summaries and prints human text. No independent long-mission CSV producer verified.
RunArchiveManifestV1 and TelemetryEnvelopeV1 use camelCase. File digests are checked,
not the canonical .NET manifest digest. Replay and DigitalTwinComparator remain upstream.

Gemini integration request: provide one JSON object per run, or array, combining the summary
with experiment_id, run_id, vehicle_id, family, profile_digest, scenario_id, scenario_digest,
initial_state, environment (include mass, payload, CG, battery, actuator degradation, wind,
current or slip as applicable), timestep, budget, sensor_profile, provenance (simulation,
physical or replay), runtime_version, git_commit_sha, integer seed, learning_arm, adt_mode,
model_hash, split (training, validation, unseen), training_set and evaluation_set identifiers.
Use explicit null for unavailable values. Missing keys mean absent. Never default a missing seed.
Include samples[] with tick, simTimeSec, correlationId (shared across paired variants),
observation, estimatedState, activeTwinModelHash, prediction, candidates, selectedDecision, motionTarget, hydroLinkCommand, virtualOutput, subsequentState, missionOutcome.
Supply synchronized scalar truth, horizon, energyStepWh, crossTrackErrorM and estX/estY in metres.
Keep actuator data strictly offline. Subsequent states must be aligned by the producer.
Trace comparisons use exact logged values and only shared tick/correlation keys.
A difference is observational. Intervention evidence and uncertainty bounds remain necessary.
Standalone traces without run metadata are inspected but excluded from matched inference.
No extrapolation from short tests to mission success.
