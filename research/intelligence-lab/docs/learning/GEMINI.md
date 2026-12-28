# Body observations v1 • offline research only

Inspected development/autonomy-integration at 2a4a3af44042b144d9d5f402310e2580e47f3454.
Sources: src/Hydronom.AI/SystemId/DynamicsSystemIdentifier.cs,
Hydronom.Core/Control/ControlDynamicsAdaptation.cs, Core vehicle profiles and physical/hydrodynamic
profiles, Runtime DigitalTwinModelRegistry and HybridAiPhysicsAndPredictiveDecision,
Simulation PredictiveRolloutEngine, Program.SilSession.cs, IntelligenceLabTelemetryExporter,
LongMissionAdaptivePerformanceTests, AutonomousCommissioningAc15To20AcceptanceTests and
AutonomyPackage03StagedCampaignTests.

C# transforms estimated world velocity to body axes using attitude. Bayesian 3x3 MAP uses nominal
priors for inverse effective mass/inertia and linear/quadratic drag ratios on surge, heave and yaw.
It can combine mass evidence from surge and heave. Sail efficiency and rudder effectiveness have
separate models. Nominal multipliers for mass and inertia are bounded at 0.25–4, drag 0.1–10,
sail/rudder effectiveness 0.25–3. Invalid or degraded candidates revert to prior
(position RMSE above 1.15 times prior + 0.03 m or wrapped heading RMSE above
1.25 times prior + 1 degree). Control adaptation separately clamps mass/inertia ratios
to 0.40–2.50. Existing registry, rollout, authority and predictive decision paths remain untouched.
The scalar Python fixed reference is illustrative and is not the C# baseline.

## Handoff
Validate each run against schemas/ObservationDataset.json. Keep the original telemetry.
Associate run, mission, scenario and training-session IDs and full profile hash. One split per
independent mission. Use nonoverlapping scenario identities. Align estimated states at t_k
with actual body wrench acting over [t_k,t_k+dt). Confirm the force timestamp convention
before adapting a producer. Units m, s, rad, N, N m. Supply estimated body surge and yaw rate,
not world X speed or yaw degrees. Include relative flow, transport delays and sensor covariance
metadata. residual_sd is positive interval acceleration error SD, not raw position uncertainty.
Do not substitute requested forces for applied forces. Store truth separately when possible.
The raw exporter snapshot has estimated positions and yaw, but lacks explicit estimated body
velocities and yaw rates in RawTickArchiveRowV1. Do not use posX or yawDeg to fill those gaps.
For UUV added mass, USV currents, UGV slip, VTOL gravity and sail apparent wind, isolate
the correct axes and environmental forces before interpreting effective coefficients.

Pinned CSV: docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135/campaign_runs.csv
Git blob 4a2df0a6cbb7197654648d9b757a2799764b9847. Stage B has 135 runs, 72,322 declared ticks.
The compressed tick archive could not be transferred. No verified disjoint C# training
records or matched Python/C# performance claim. No changes to existing v1 contracts.
