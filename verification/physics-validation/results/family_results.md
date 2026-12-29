# Araç ailesi doğrulama sonuçları

Tested source `53dab558650dbd9c124265b972b7092124d34356`, lab head `53dab558650dbd9c124265b972b7092124d34356`, seed `20261230`.
Production sources identical to `44c663533402305c7f611c56434aad2d34491bf5`: `True`.


## Derun UUV

Pass 17, Fail 4, Absent 0.

- `E01-LIVE-V` [LiveCoreIntegrator] **Pass**: vx=1.33333333 m/s
- `E01-LIVE-X` [LiveCoreIntegrator] **Pass**: x=0.68 m; surekli analitik=0.666666667 m; Euler kapali bicim=0.68 m; surekli sapma=0.0133333333 m
- `E01-LIB-X` [SimulationLibrary] **Pass**: x=0.666666667 m; vx=1.33333333 m/s
- `E02-LIB-W` [SimulationLibrary] **Pass**: wz=2.73972603 rad/s
- `E03-LIVE-UUV` [LiveCoreIntegrator] **Fail**: z=-2 m; vz=0 m/s; z_ref=-1.60194546 m; Fnet=1.55827669 N
- `E04-LIVE` [LiveCoreIntegrator] **Pass**: vx=0.802171606 m/s; v_term=0.802171606 m/s; profile cap=1.2
- `E04-LIVE-CAP` [LiveCoreIntegrator] **Fail**: vx_capped=1.2; v_term=1.28496222; cap=1.2
- `E05-LIVE` [LiveCoreIntegrator] **Pass**: vx=0.305698123 m/s
- `E05-LIB` [SimulationLibrary] **Pass**: vx=0.305689565
- `E07-LIVE` [LiveCoreIntegrator] **Fail**: z=-1.5 m; vz=0 m/s; z_ref=-1.37883158 m; F_net_ref=1.55827669 N; V=0.0137 m^3 (JSON, ölçüm değil)
- `E07-LIB` [SimulationLibrary] **Pass**: Fz=1.55827669 N
- `E08-LIVE` [LiveCoreIntegrator] **Fail**: tau_inferred=0 N·m; tau_ref=-1.3924683 N·m; roll=12 deg; GM_profile=0.05 m
- `E08-LIB` [SimulationLibrary] **Pass**: tau_x=-1.3924683 N·m; small-angle ref=-1.3924683
- `E09-LIB` [SimulationLibrary] **Pass**: Fx=0 N; Fz=1.55827669 N; Fz_hydro=1.55827669
- `E10-LIB` [SimulationLibrary] **Pass**: KE0=0.0656298231; KE1=0.0656298231; rel=2.11455511E-15
- `E11-LIB` [SimulationLibrary] **Pass**: |dv|=0
- `E12-LIB` [SimulationLibrary] **Pass**: max | |q|-1 | = 2.22044605E-16
- `E14-LIVE` [LiveCoreIntegrator] **Pass**: observed order (last halving)=1
- `E14-LIB` [SimulationLibrary] **Pass**: last observed order=4.0071528; finest abs error=2.32869279E-13
- `E15-LIVE-DERUN` [LiveCoreIntegrator] **Pass**: vx_dt0.10=0.341274308; vx_sliced=0.341274382
- `E01-hydronom_uuv_main_2026` [LiveCoreIntegrator] **Pass**: vx=0.37037037 m/s; m=13.5 kg

## generic rigid body

Pass 1, Fail 1, Absent 0.

- `E02-LIVE-W` [LiveCoreIntegrator] **Pass**: wz=0.222222222 rad/s (12.7323954 deg/s)
- `E10-LIVE` [LiveCoreIntegrator] **Fail**: KE0=0.625988798 J; KE1=0.630912176 J; rel=0.00786496254

## Quad UAV

Pass 6, Fail 0, Absent 1.

- `E03-LIVE-Z` [LiveRuntimeSequence] **Pass**: z=6.59071696 m; vz=-5.61523666 m/s; z_drag_ref=6.63275855; z_vacuum=5.096675
- `E03-LIB-Z` [SimulationLibrary] **Pass**: z=5.096675 m
- `E16-LIVE-HOVER-F` [LiveFamilyPhysics] **Pass**: Fz=0 N; T=31.38128 N
- `E16-LIVE-GROUNDSPD` [LiveFamilyPhysics] **Absent**: wind-relative drag unmeasured; AerialFlightPhysics signature has no wind argument
- `E20-LIVE` [LiveRuntimeSequence] **Pass**: z=2; vz=0; T=31.38128 N
- `E20-LIB` [SimulationLibrary] **Pass**: Fz=31.38128; Tz=0
- `E01-hydronom_uav_quad_ref` [LiveCoreIntegrator] **Pass**: vx=1.5625 m/s; m=3.2 kg

## generic

Pass 3, Fail 1, Absent 0.

- `E06-LIVE` [LiveCoreIntegrator] **Pass**: vx=0.999999999; v_ref=0.999999999; v_t=1
- `E11-LIVE` [LiveCoreIntegrator] **Pass**: |dv|=0
- `E12-LIVE` [LiveCoreIntegrator] **Pass**: max | |q|-1 | = 2.22044605E-16
- `E15-MASS-FLOOR` [LiveCoreIntegrator] **Fail**: vx=0.02; expected=0.04

## Mavera USV

Pass 1, Fail 2, Absent 0.

- `E09-LIVE` [LiveRuntimeSequence] **Fail**: applied current force Fx=2.48 N; ax=-0.113340576 m/s^2; vx=0.397733188
- `E09-LIVE-QUAD` [LiveRuntimeSequence] **Fail**: F_live=2.48 N; F_relative=4.368 N
- `E01-hydronom_usv_mavera_2026` [LiveCoreIntegrator] **Pass**: vx=0.303030303 m/s; m=16.5 kg

## Orientation

Pass 2, Fail 0, Absent 0.

- `E13-CORE` [LiveCoreIntegrator] **Pass**: max|err|=5.43895982E-16 over 16 seeded samples; last RightWorld=Vec3 { X = -0.831433745167939, Y = -0.5074473677155098, Z = 0.22630752615548347, Length = 1 }
- `E13-YAW` [LiveCoreIntegrator] **Pass**: ForwardWorld=Vec3 { X = 2.220446049250313E-16, Y = 1, Z = 0, Length = 1 }

## ARAZI UGV

Pass 5, Fail 1, Absent 2.

- `E15-LIVE-ARAZI` [LiveCoreIntegrator] **Fail**: vx_dt0.10=0.313157895; vx_sliced=0.326315789; liveDragX=0
- `E18-LIVE` [LiveRuntimeSequence] **Absent**: live slope response unmeasured; Runtime ground path has no slope input
- `E18-LIB` [SimulationLibrary] **Pass**: speed=9.29947247E-14 m/s; x=0.00183030845; m g sin=64.7104623 N; hold=True
- `E19-LIVE` [LiveFamilyPhysics] **Pass**: Fy=-44; formula=-44
- `E19-SAT` [LiveFamilyPhysics] **Pass**: Fy=-120
- `E19-LIB` [SimulationLibrary] **Pass**: N=180 N; |Ftan|=99.121613 N; muN=99 N; Fy=-99.0747337 N; Fy*vy=-59.4448402 W
- `E19-SLIPRATIO` [LiveFamilyPhysics] **Absent**: slip ratio unmeasured; GroundTirePhysics source has no slip-ratio symbol
- `E01-hydronom_ugv_arazi_ref` [LiveCoreIntegrator] **Pass**: vx=0.131578947 m/s; m=38 kg

## Demirag VTOL

Pass 2, Fail 1, Absent 0.

- `E16-LIB-VTOL` [SimulationLibrary] **Fail**: |F|_east=10.0151858; |F|_north=14.9690934; dF=4.95390758
- `E20-LIVE-VTOL` [LiveRuntimeSequence] **Pass**: z=3; vz=0
- `E01-hydronom_vtol_demirag_2026` [LiveCoreIntegrator] **Pass**: vx=0.588235294 m/s; m=8.5 kg

## Yelkin sailboat

Pass 3, Fail 2, Absent 0.

- `E17-ZERO` [LiveFamilyPhysics] **Pass**: |F|=0
- `E17-APP` [LiveFamilyPhysics] **Pass**: app=6.18465844; ref=6.18465844
- `E17-UNITS` [LiveRuntimeSequence] **Fail**: Tz_runtime_source=-216.11792; Tz_rad=-19.6085785; Source-derived: ApplySailEnvironment constructs RigidBody6DofState with VehicleState.AngularVelocity (deg/s) and does not call FromVehicleState.
- `E17-HEEL` [LiveRuntimeSequence] **Fail**: roll_before=8; roll_after=0; model heel=-13.346133
- `E01-hydronom_sailboat_yelkin_2026` [LiveCoreIntegrator] **Pass**: vx=0.119047619 m/s; m=42 kg

## Surface MK1

Pass 1, Fail 0, Absent 0.

- `E01-hydronom_surface_mk1` [LiveCoreIntegrator] **Pass**: vx=0.416666667 m/s; m=12 kg

## Mini ROV

Pass 1, Fail 0, Absent 0.

- `E01-hydronom_mini_rov_2026` [LiveCoreIntegrator] **Pass**: vx=2.08333333 m/s; m=2.4 kg

