# Araç ailesi doğrulama sonuçları

Tested source `1eb1b445bc9fcfd50129cd393ce187cbd120290e`, lab head `1eb1b445bc9fcfd50129cd393ce187cbd120290e`, seed `20261230`.
Production sources identical to `44c663533402305c7f611c56434aad2d34491bf5`: `False`.


## Derun UUV

Pass 33, Fail 0, Absent 0.

- `E01-LIVE-V` [LiveCoreIntegrator] **Pass**: vx=1.33333333 m/s
- `E01-LIVE-X` [LiveCoreIntegrator] **Pass**: x=0.68 m; surekli analitik=0.666666667 m; Euler kapali bicim=0.68 m; surekli sapma=0.0133333333 m
- `E01-LIB-X` [SimulationLibrary] **Pass**: x=0.666666667 m; vx=1.33333333 m/s
- `E02-LIB-W` [SimulationLibrary] **Pass**: wz=2.73972603 rad/s
- `E03-LIVE-UUV` [LiveVehiclePlant] **Pass**: z=-1.60194546 m; vz=0.0936465746 m/s; z_ref=-1.60194546 m; Fnet=1.55827669 N
- `E04-LIVE` [LiveCoreIntegrator] **Pass**: vx=0.802171606 m/s; v_term=0.802171606 m/s; profile cap=1,2
- `E04-LIVE-CAP` [LiveVehiclePlant] **Pass**: vx=1.28496222; v_term=1.28496222; envelope=1,2; envelope left reported=True
- `E05-LIVE` [LiveCoreIntegrator] **Pass**: vx=0.305698123 m/s
- `E05-LIB` [SimulationLibrary] **Pass**: vx=0.305689565
- `E07-LIVE` [LiveVehiclePlant] **Pass**: z=-1.37883158 m; vz=0.0875229813 m/s; z_ref=-1.37883158 m; F_net_ref=1.55827669 N; V=0,0137 m^3 (JSON, ölçüm değil)
- `E07-LIB` [SimulationLibrary] **Pass**: Fz=1.55827669 N
- `E08-LIVE` [LiveVehiclePlant] **Pass**: tau_inferred=-1.38816857 N·m; tau_ref=-1.3924683 N·m; roll=11.999951 deg; GM_profile=0.05 m
- `E08-LIB` [SimulationLibrary] **Pass**: tau_x=-1.3924683 N·m; small-angle ref=-1.3924683
- `E09-LIB` [SimulationLibrary] **Pass**: Fx=0 N; Fz=1.55827669 N; Fz_hydro=1.55827669
- `E10-LIB` [SimulationLibrary] **Pass**: KE0=0.0656298231; KE1=0.0656298231; rel=1.9030996E-15
- `E11-LIB` [SimulationLibrary] **Pass**: |dv|=0
- `E12-LIB` [SimulationLibrary] **Pass**: max | |q|-1 | = 2.22044605E-16
- `E14-LIVE` [LiveCoreIntegrator] **Pass**: observed order (last halving)=1
- `E14-LIB` [SimulationLibrary] **Pass**: last observed order=4.00713272; finest abs error=2.32869279E-13
- `E15-LIVE-DERUN` [LiveCoreIntegrator] **Pass**: vx_dt0.10=0.341274308; vx_sliced=0.341274382
- `E01-hydronom_uuv_main_2026` [LiveCoreIntegrator] **Pass**: vx=0.37037037 m/s; m=13,5 kg
- `E21-LIVE-ENERGY` [LiveVehiclePlant] **Pass**: measured=0.625988798; reference=0.625988798
- `E21-LIVE-ORDER` [LiveVehiclePlant] **Pass**: measured=4.01782181; reference=4
- `E22-LIVE-BUDGET` [LiveVehiclePlant] **Pass**: measured=7.02174038; reference=7.02174036
- `I03-BALLAST` [LiveVehiclePlant] **Pass**: measured=-21.2123256; reference=-21.2123256
- `I04-CARRIED-WATER` [LiveVehiclePlant] **Pass**: measured=-19.7005713; reference=-19.7005713
- `I05-LOAD` [LiveVehiclePlant] **Pass**: measured=-21.8673176; reference=-21.8673176
- `I06-VOLUME` [LiveVehiclePlant] **Pass**: measured=-18.986794; reference=-18.986794
- `I07-SHIPPED-BALLAST` [LiveVehiclePlant] **Pass**: measured=0.0137; reference=0.0137
- `I08-ENERGY-PATH` [LiveVehiclePlant] **Pass**: measured=5.65631248; reference=5.65630437
- `I10-SURFACE` [LiveVehiclePlant] **Pass**: measured=-0.146509968; reference=-0.146509968
- `I11-SENSITIVITY` [LiveVehiclePlant] **Pass**: measured=-0.391531817; reference=-0.391534771
- `I12-CONVERGENCE` [LiveVehiclePlant] **Pass**: measured=4.05484289; reference=4

## generic rigid body

Pass 2, Fail 0, Absent 0.

- `E02-LIVE-W` [LiveCoreIntegrator] **Pass**: wz=0.222222222 rad/s (12.7323954 deg/s)
- `E10-LIVE` [LiveCoreIntegrator] **Pass**: KE0=0.625988798 J; KE1=0.625988798 J; rel=6.53730879E-13

## Quad UAV

Pass 7, Fail 0, Absent 0.

- `E03-LIVE-Z` [LiveVehiclePlant] **Pass**: z=6.63275855 m; vz=-5.59759819 m/s; z_drag_ref=6.63275855; z_vacuum=5.096675
- `E03-LIB-Z` [SimulationLibrary] **Pass**: z=5.096675 m
- `E16-LIVE-HOVER-F` [LiveFamilyPhysics] **Pass**: Fz=0 N; T=31.38128 N
- `E16-LIVE-GROUNDSPD` [LiveVehiclePlant] **Pass**: Fx_wind=v: 0 N, canlı gövde 0 N; Fx_calm=-6 N
- `E20-LIVE` [LiveVehiclePlant] **Pass**: z=2; vz=0; T=31.38128 N
- `E20-LIB` [SimulationLibrary] **Pass**: Fz=31.38128; Tz=0
- `E01-hydronom_uav_quad_ref` [LiveCoreIntegrator] **Pass**: vx=1.5625 m/s; m=3,2 kg

## generic

Pass 4, Fail 0, Absent 0.

- `E06-LIVE` [LiveCoreIntegrator] **Pass**: vx=0.999999999; v_ref=0.999999999; v_t=1
- `E11-LIVE` [LiveCoreIntegrator] **Pass**: |dv|=0
- `E12-LIVE` [LiveCoreIntegrator] **Pass**: max | |q|-1 | = 2.22044605E-16
- `E15-MASS-FLOOR` [LiveCoreIntegrator] **Pass**: vx=0.04; expected=0.04

## Mavera USV

Pass 8, Fail 0, Absent 0.

- `E09-LIVE` [LiveVehiclePlant] **Pass**: drag Fx=0 N; ax=0 m/s^2; vx=0.4
- `E09-LIVE-QUAD` [LiveVehiclePlant] **Pass**: F_live=4.368 N; F_relative=4.368 N
- `E01-hydronom_usv_mavera_2026` [LiveCoreIntegrator] **Pass**: vx=0.303030303 m/s; m=16,5 kg
- `E23-LIVE-ROLL` [LiveVehiclePlant] **Pass**: measured=0.35921235; reference=0.359195042
- `E23-LIVE-DRAFT` [LiveVehiclePlant] **Pass**: measured=-0.00966141569; reference=-0.00966141569
- `I01-GM` [LiveVehiclePlant] **Pass**: measured=-28.6309722; reference=-28.646239
- `I02-DRAFT` [LiveVehiclePlant] **Pass**: measured=-0.00966141569; reference=-0.00966141569
- `I09-MOMENTUM` [LiveVehiclePlant] **Pass**: measured=44.6733916; reference=44.6734237

## Orientation

Pass 2, Fail 0, Absent 0.

- `E13-CORE` [LiveCoreIntegrator] **Pass**: max|err|=5.43895982E-16 over 16 seeded samples; last RightWorld=Vec3 { X = -0,831433745167939, Y = -0,5074473677155098, Z = 0,22630752615548347, Length = 1 }
- `E13-YAW` [LiveCoreIntegrator] **Pass**: ForwardWorld=Vec3 { X = -2,220446049250313E-16, Y = 1,0000000000000002, Z = 0, Length = 1,0000000000000002 }

## ARAZI UGV

Pass 11, Fail 0, Absent 0.

- `E15-LIVE-ARAZI` [LiveCoreIntegrator] **Pass**: vx_dt0.10=0.326315789; vx_sliced=0.326315789; liveDragX=0
- `E18-LIVE` [LiveVehiclePlant] **Pass**: speed=5.0698205E-09 m/s; moved=0.00326972702 m; traction=64.7104593 N; m g sin=64.7104623 N
- `E18-LIB` [SimulationLibrary] **Pass**: speed=9.29972498E-14 m/s; x=0.00183030845; m g sin=64.7104623 N; hold=True
- `E19-LIVE` [LiveFamilyPhysics] **Pass**: Fy=-44; formula=-44
- `E19-SAT` [LiveFamilyPhysics] **Pass**: Fy=-120
- `E19-LIB` [SimulationLibrary] **Pass**: N=180 N; |Ftan|=99.121613 N; muN=99 N; Fy=-99.0747337 N; Fy*vy=-59.4448402 W
- `E19-SLIPRATIO` [LiveVehiclePlant] **Pass**: kappa=0.0397105123; reported=0.0397150049; reference=0.0376707941; traction=84.9369898 N; v=1.9399451 m/s
- `E01-hydronom_ugv_arazi_ref` [LiveCoreIntegrator] **Pass**: vx=0.131578947 m/s; m=38 kg
- `E18-LIVE-SLIDE` [LiveVehiclePlant] **Pass**: measured=0.928823501; reference=0.930293705
- `E24-LIVE-BRAKE` [LiveVehiclePlant] **Pass**: measured=0.91075147; reference=0.916388747
- `E24-LIVE-CLIMB` [LiveVehiclePlant] **Pass**: measured=-1; reference=-1

## Demirag VTOL

Pass 3, Fail 0, Absent 0.

- `E16-LIB-VTOL` [SimulationLibrary] **Pass**: |F|_east=10.0151858; |F|_north=10.0151858; dF=1.77635684E-15
- `E20-LIVE-VTOL` [LiveVehiclePlant] **Pass**: z=3; vz=0
- `E01-hydronom_vtol_demirag_2026` [LiveCoreIntegrator] **Pass**: vx=0.588235294 m/s; m=8,5 kg

## Yelkin sailboat

Pass 5, Fail 0, Absent 0.

- `E17-ZERO` [LiveFamilyPhysics] **Pass**: |F|=0
- `E17-APP` [LiveFamilyPhysics] **Pass**: app=6.18465844; ref=6.18465844
- `E17-UNITS` [LiveRuntimeSequence] **Pass**: Tz_runtime_source=-19.6085785; Tz_rad=-19.6085785; Source-derived: ApplySailEnvironment uses FromVehicleState.
- `E17-HEEL` [LiveRuntimeSequence] **Pass**: roll_before=8; roll_after=8; model heel=-13.346133
- `E01-hydronom_sailboat_yelkin_2026` [LiveCoreIntegrator] **Pass**: vx=0.119047619 m/s; m=42 kg

## Surface MK1

Pass 1, Fail 0, Absent 0.

- `E01-hydronom_surface_mk1` [LiveCoreIntegrator] **Pass**: vx=0.416666667 m/s; m=12 kg

## Mini ROV

Pass 1, Fail 0, Absent 0.

- `E01-hydronom_mini_rov_2026` [LiveCoreIntegrator] **Pass**: vx=2.08333333 m/s; m=2,4 kg

