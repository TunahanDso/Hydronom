using Hydronom.Core.Domain;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Integration;

namespace Hydronom.PhysicsValidation;

public static class Experiments
{
    public static IReadOnlyList<ExperimentRecord> RunAll(LabContext ctx)
    {
        var rows = new List<ExperimentRecord>();
        rows.AddRange(ConstantForce(ctx));
        rows.AddRange(ConstantTorque(ctx));
        rows.AddRange(FreeFall(ctx));
        rows.AddRange(TerminalVelocity(ctx));
        rows.AddRange(LinearDrag(ctx));
        rows.AddRange(QuadraticDrag(ctx));
        rows.AddRange(Buoyancy(ctx));
        rows.AddRange(HydrostaticRestoring(ctx));
        rows.AddRange(RelativeCurrent(ctx));
        rows.AddRange(Energy(ctx));
        rows.AddRange(Momentum(ctx));
        rows.AddRange(Quaternion(ctx));
        rows.AddRange(FrameRoundTrip(ctx));
        rows.AddRange(IntegrationConvergenceProbe(ctx));
        rows.AddRange(TimestepSensitivity(ctx));
        rows.AddRange(WindForce(ctx));
        rows.AddRange(SailApparentWind(ctx));
        rows.AddRange(GroundSlope(ctx));
        rows.AddRange(TireSlip(ctx));
        rows.AddRange(RotorThrust(ctx));
        rows.AddRange(FamilyCoverage(ctx));
        rows.AddRange(PlantExperiments.RunAll(ctx));
        rows.AddRange(IndependentExperiments.RunAll(ctx));
        return rows;
    }

    private static IEnumerable<ExperimentRecord> ConstantForce(LabContext ctx)
    {
        const double F = 18.0, m = 13.5, T = 1.0, dt = 0.02;
        double vRef = AnalyticReferences.ConstantForceVelocity(F, m, T);
        double xRef = AnalyticReferences.ConstantForcePosition(F, m, T);
        var derun = ctx.Derun;
        var state = ExperimentFactory.Rest(-1.0);
        int n = (int)Math.Round(T / dt);
        for (int i = 0; i < n; i++)
            state = PlantAdapters.IntegrateMarine(state, derun, new Vec3(F, 0, 0), Vec3.Zero, dt, zeroDrag: true, maxSpeed: 50);
        double vLive = state.LinearVelocity.X;
        double xLive = state.Position.X;
        yield return ExperimentFactory.Make(ctx, "E01-LIVE-V", "Sabit kuvvet altında hız",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "Derun UUV",
            "v = F t / m",
            "Sürükleme sıfır; gövde +X kuvveti; yerçekimi yok.",
            "N, kg, s, m/s",
            "Hız analitik değere oturur.",
            $"vx={ErrorMath.Fmt(vLive)} m/s",
            vRef, vLive, 1e-9,
            "Sıfır sürüklemede yarı-örtük Euler hızı analitik ile aynıdır; 1e-9 sayısal yuvarlama payıdır.",
            "dt<=0.05 s, |F|/m sonlu, hız tavanı kapalı.",
            ErrorMath.Compare(vLive, vRef, 1e-9, 1e-9),
            $"F={F} N; m={m} kg; T={T} s; dt={dt} s; drag=0");

        double xEuler = AnalyticReferences.SemiImplicitEulerPosition(F, m, dt, T);
        yield return ExperimentFactory.Make(ctx, "E01-LIVE-X", "Sabit kuvvet altında konum",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "Derun UUV",
            "Sürekli analitik x = F t^2 / (2 m). Yarı-örtük Euler kapalı biçimi x = a dt^2 N(N+1)/2.",
            "Aynı koşu. Bu satır sürekli analitiğe göre sapmayı ve Euler kapalı biçimini birlikte raporlar.",
            "m",
            "Yarı-örtük Euler konumu sürekli analitiğin 0.5 a dt T kadar önündedir. Bu, dt kırpması değildir.",
            $"x={ErrorMath.Fmt(xLive)} m; surekli analitik={ErrorMath.Fmt(xRef)} m; Euler kapali bicim={ErrorMath.Fmt(xEuler)} m; surekli sapma={ErrorMath.Fmt(xLive - xRef)} m",
            xEuler, xLive, 1e-9,
            "Beklenen değer yöntem kapalı biçimidir. 1e-9 m yuvarlama payıdır. Sürekli analitiğe göre 0.0133 m sapma birinci mertebe yöntem sınırıdır, NEPTUNE-003 dt kırpması değildir ve tek başına kusur sayılmaz.",
            "dt=0.02 s, T=1 s, sürükleme 0, dt<=0.05 s.",
            ErrorMath.Compare(xLive, xEuler, 1e-9, 1e-9),
            $"F={F} N; m={m} kg; T={T} s; dt={dt} s; drag=0",
            null,
            "Yöntem sınırlaması: semi-implicit Euler. NEPTUNE-003 ayrı E15 satırındadır.");

        var engine = PlantAdapters.CreateLibraryEngine(derun, ExternalWrenchOnlyDynamicsModel.Instance, dt,
            new RigidBody6DofState(new Vec3(0, 0, -1), Orientation.Zero, Vec3.Zero, Vec3.Zero));
        for (int i = 0; i < n; i++)
            engine.StepStateOnly(new Wrench6Dof(new Vec3(F, 0, 0), Vec3.Zero));
        double xLib = engine.CurrentState.PositionWorldM.X;
        double vLib = engine.CurrentState.LinearVelocityWorldMps.X;
        yield return ExperimentFactory.Make(ctx, "E01-LIB-X", "Sabit kuvvet, kütüphane RK4 konum",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "x = F t^2 / (2 m)",
            "RK4 sabit kuvvet; ek kütle kapalı.",
            "m",
            "RK4 sabit ivmede konumu makine hassasiyetinde tutar.",
            $"x={ErrorMath.Fmt(xLib)} m; vx={ErrorMath.Fmt(vLib)} m/s",
            xRef, xLib, 1e-10,
            "RK4 polinom yörüngede yuvarlama düzeyinde kalır; 1e-10 m yeterlidir.",
            "dt=0.02 s, T=1 s.",
            ErrorMath.Compare(xLib, xRef, 1e-10, 1e-10),
            $"F={F} N; m={derun.MassKg} kg; dt={dt} s; RK4");
    }

    private static IEnumerable<ExperimentRecord> ConstantTorque(LabContext ctx)
    {
        const double tau = 0.4, I = 1.8, T = 1.0, dt = 0.02;
        double wRef = AnalyticReferences.ConstantTorqueOmega(tau, I, T);
        var state = ExperimentFactory.Rest();
        int n = (int)Math.Round(T / dt);
        var inertia = new Vec3(1.2, 1.5, I);
        for (int i = 0; i < n; i++)
            state = PlantAdapters.IntegrateAdvanced(state, 10.0, inertia, Vec3.Zero, new Vec3(0, 0, tau), dt);
        double wLive = state.AngularVelocity.Z * Math.PI / 180.0;
        yield return ExperimentFactory.Make(ctx, "E02-LIVE-W", "Sabit moment altında açısal hız",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "generic rigid body",
            "omega = tau t / I",
            "Tek eksen; jiroskopik terim bu eksende sıfırdır; sönüm yok.",
            "N·m, kg·m^2, rad/s",
            "Yaw hızı analitik değere oturur.",
            $"wz={ErrorMath.Fmt(wLive)} rad/s ({ErrorMath.Fmt(state.AngularVelocity.Z)} deg/s)",
            wRef, wLive, 1e-9,
            "Tek eksen sabit momentte yarı-örtük Euler hızı tamdır.",
            "dt<=0.05 s.",
            ErrorMath.Compare(wLive, wRef, 1e-9, 1e-9),
            $"tau={tau} N·m; Izz={I}; T={T}; dt={dt}");

        var profile = ctx.Derun;
        var engine = PlantAdapters.CreateLibraryEngine(profile, ExternalWrenchOnlyDynamicsModel.Instance, dt);
        for (int i = 0; i < n; i++)
            engine.StepStateOnly(new Wrench6Dof(Vec3.Zero, new Vec3(0, 0, tau)));
        double wLib = engine.CurrentState.AngularVelocityBodyRadPerSec.Z;
        double wLibRef = AnalyticReferences.ConstantTorqueOmega(tau, profile.InertiaKgM2.Z, T);
        yield return ExperimentFactory.Make(ctx, "E02-LIB-W", "Sabit moment, kütüphane RK4",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "omega = tau t / Izz",
            "Sönüm yok; tek eksen.",
            "rad/s",
            "RK4 açısal hızı analitik tutar.",
            $"wz={ErrorMath.Fmt(wLib)} rad/s",
            wLibRef, wLib, 1e-10,
            "RK4 sabit açısal ivmede yuvarlama düzeyindedir.",
            "dt=0.02 s.",
            ErrorMath.Compare(wLib, wLibRef, 1e-10, 1e-10),
            $"tau={tau}; Izz={profile.InertiaKgM2.Z}; dt={dt}");
    }

    private static IEnumerable<ExperimentRecord> FreeFall(LabContext ctx)
    {
        const double T = 1.0, dt = 0.01, z0 = 10.0;
        double zVac = AnalyticReferences.FreeFallPosition(T, z0);
        var quad = ctx.Quad;
        const double liveDragZ = 4.0; // AerialFlightPhysics MinFuselageLinearDragZ; not a measurement.
        double zDrag = AnalyticReferences.LinearDragForcedPositionZ(T, quad.MassKg, liveDragZ, -quad.MassKg * AnalyticReferences.StandardGravityMps2, z0, 0.0);

        int n = (int)Math.Round(T / dt);
        var live = new LivePlant(ctx, quad, ExperimentFactory.Rest(z0), new() { Ground = new GroundPlane(0, 0, 0) }).Run(T, dt).State;
        yield return ExperimentFactory.Make(ctx, "E03-LIVE-Z", "Serbest düşüş, canlı hava bitkisi",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Quad UAV",
            "m vz' = -m g - c vz; vakum limiti z = z0 - 0.5 g t^2",
            "İtki yok. Canlı AerialFlightPhysics g ve c_z=max(4, 6*profil) uygular. c_z ölçüm değildir.",
            "m, m/s",
            "Araç düşer; sürükleme vakum analitiğinden daha yavaş düşüş üretir.",
            $"z={ErrorMath.Fmt(live.Position.Z)} m; vz={ErrorMath.Fmt(live.LinearVelocity.Z)} m/s; z_drag_ref={ErrorMath.Fmt(zDrag)}; z_vacuum={ErrorMath.Fmt(zVac)}",
            zDrag, live.Position.Z, 0.08,
            "RK2/Euler + doğrusal sürükleme için 8 cm, 1 s düşüşte yöntem payıdır. Vakum referansı ayrıca raporlanır.",
            "T=1 s, z0=10 m, dt=0.01 s, z>0.",
            live.Position.Z < z0 - 1.0 ? ErrorMath.Compare(live.Position.Z, zDrag, 0.08, 0.02) : Outcome.Fail,
            $"z0={z0}; T={T}; dt={dt}; thrust=0; cz={liveDragZ}");

        var derun = ctx.Derun;
        double fNetUuv = AnalyticReferences.BuoyancyNetForceN(derun.MassKg, derun.DisplacedVolumeM3, derun.FluidDensityKgM3);
        const double Tuuv = 5.0;
        var uuv = new LivePlant(ctx, derun, ExperimentFactory.Rest(-2.0)).Run(Tuuv, dt).State;
        double dzRef = AnalyticReferences.IntegrateVerticalDisplacement(Tuuv, derun.MassKg, fNetUuv, derun.LiveLinearDrag.Z, derun.LiveQuadraticDrag.Z);
        double zRefUuv = -2.0 + dzRef;
        yield return ExperimentFactory.Make(ctx, "E03-LIVE-UUV", "Serbest düşüş, canlı Derun",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Derun UUV",
            "m vz' = (rho V - m) g - c1 vz - c2 vz|vz|; z(T) bağımsız RK4 ile.",
            "Profil V, rho ve sürükleme varsayımdır, ölçüm değildir. Canlı adım artık VehiclePlant'tir.",
            "m",
            "İtkisiz Derun net yüzdürme ve heave sürüklemesiyle yükselmelidir.",
            $"z={ErrorMath.Fmt(uuv.Position.Z)} m; vz={ErrorMath.Fmt(uuv.LinearVelocity.Z)} m/s; z_ref={ErrorMath.Fmt(zRefUuv)} m; Fnet={ErrorMath.Fmt(fNetUuv)} N",
            zRefUuv, uuv.Position.Z, 0.02,
            "1 s yükselişte 2 cm, bağımsız RK4 ve canlı yöntem farkı için paydır. Canlı konum referanstan saparsa hidrostatik yoktur.",
            "T=5 s, z0=-2 m, itki 0, tam batık varsayımı.",
            ErrorMath.Compare(uuv.Position.Z, zRefUuv, 0.03, 0.02),
            "Derun live VehiclePlant, F=0, T=5 s",
            "NEPTUNE-002");

        double zRef = zVac;
        var libProfile = quad;
        var gravity = new GravityDynamicsModel();
        var engine = PlantAdapters.CreateLibraryEngine(libProfile, gravity, dt,
            new RigidBody6DofState(new Vec3(0, 0, z0), Orientation.Zero, Vec3.Zero, Vec3.Zero));
        for (int i = 0; i < n; i++)
            engine.StepStateOnly();
        double zLib = engine.CurrentState.PositionWorldM.Z;
        yield return ExperimentFactory.Make(ctx, "E03-LIB-Z", "Serbest düşüş, kütüphane RK4 + GravityDynamicsModel",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Quad UAV",
            "z = z0 - 0.5 g t^2",
            "Yalnız yerçekimi; sürükleme yok.",
            "m",
            "RK4 serbest düşüşü analitik tutar.",
            $"z={ErrorMath.Fmt(zLib)} m",
            zRef, zLib, 1e-10,
            "RK4 sabit ivmede yuvarlama düzeyindedir.",
            "dt=0.01 s, T=1 s.",
            ErrorMath.Compare(zLib, zRef, 1e-10, 1e-9),
            $"z0={z0}; dt={dt}; GravityDynamicsModel");
    }

    private static IEnumerable<ExperimentRecord> TerminalVelocity(LabContext ctx)
    {
        var derun = ctx.Derun;
        double F = 18.0;
        double c1 = derun.LiveLinearDrag.X;
        double c2 = derun.LiveQuadraticDrag.X;
        double vTerm = AnalyticReferences.MixedDragTerminalVelocity(F, c1, c2);
        var state = ExperimentFactory.Rest(-1.0);
        const double dt = 0.02;
        for (int i = 0; i < 1500; i++)
            state = PlantAdapters.IntegrateMarine(state, derun, new Vec3(F, 0, 0), Vec3.Zero, dt, maxSpeed: 50);
        double v = state.LinearVelocity.X;
        yield return ExperimentFactory.Make(ctx, "E04-LIVE", "Karışık sürüklemede uç hız, canlı Derun",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "Derun UUV",
            "c1 v + c2 v^2 = F",
            "Sabit gövde kuvveti; profil sidecar sürüklemesi. Katsayılar ölçüm değildir.",
            "m/s",
            "Uzun sürede hız uç hıza oturur. Profil tavanı 1.2 m/s uygulanırsa denge kesilir.",
            $"vx={ErrorMath.Fmt(v)} m/s; v_term={ErrorMath.Fmt(vTerm)} m/s; profile cap={derun.MaxSimulationSpeedMps}",
            vTerm, v, 0.02,
            "30 s sonra karışık sürükleme dengesi 2 cm/s içinde olmalıdır. Tavan keserse hata büyür.",
            "F=18 N, Derun canlı sürükleme, dt=0.02 s, 30 s.",
            ErrorMath.Compare(v, vTerm, 0.02, 0.03),
            $"F={F}; c1={c1}; c2={c2}; sidecar={derun.UsedSidecarHydrodynamics}",
            v > derun.MaxSimulationSpeedMps + 0.05 ? "NEPTUNE-017" : "NEPTUNE-019");

        const double Fcap = 40.0;
        double vTermCap = AnalyticReferences.MixedDragTerminalVelocity(Fcap, c1, c2);
        // Deep and trimmed to neutral, so that only surge remains.
        var free = new LivePlant(ctx, derun, ExperimentFactory.Rest(-50.0));
        double trim = -AnalyticReferences.BuoyancyNetForceN(derun.MassKg, derun.DisplacedVolumeM3, derun.FluidDensityKgM3);
        var capped = free.Run(30, dt, new Vec3(Fcap, 0, trim)).State;
        yield return ExperimentFactory.Make(ctx, "E04-LIVE-CAP", "Uç hız ve profil hız tavanı",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Derun UUV",
            "Dinamik denge v_term; tavan ayrı bir doyumdur.",
            "F=40 N seçildi ki sürükleme dengesi 1.2 m/s tavanının üstüne çıksın. Tavan ölçülmüş zarf değildir.",
            "m/s",
            "Tavan, uç hız tavanın üstündeyse dengeyi keser.",
            $"vx={ErrorMath.Fmt(capped.LinearVelocity.X)}; v_term={ErrorMath.Fmt(vTermCap)}; envelope={derun.MaxSimulationSpeedMps}; envelope left reported={free.Last.EnvelopeLeft}",
            vTermCap, capped.LinearVelocity.X, 0.02,
            "Tavan etkinse ölçülen hız v_term olamaz.",
            "F=40 N, profil tavanı açık.",
            ErrorMath.Compare(capped.LinearVelocity.X, vTermCap, 0.02, 0.03),
            $"F={Fcap}; maxSpeed={derun.MaxSimulationSpeedMps}",
            "NEPTUNE-017");
    }

    private static IEnumerable<ExperimentRecord> LinearDrag(LabContext ctx)
    {
        const double m = 13.5, c = 8.0, v0 = 1.0, T = 2.0, dt = 0.02;
        double vRef = AnalyticReferences.LinearDragVelocity(T, m, c, 0.0, v0);
        var profile = ctx.Derun;
        var state = ExperimentFactory.Rest(-1.0, vel: new Vec3(v0, 0, 0));
        int n = (int)Math.Round(T / dt);
        for (int i = 0; i < n; i++)
        {
            var loaded = state.ClearForces();
            state = loaded.IntegrateMarine(dt, m, new Vec3(1, 1, 1), new Vec3(c, 0, 0), Vec3.Zero, Vec3.Zero, Vec3.Zero, 50, 720);
        }
        yield return ExperimentFactory.Make(ctx, "E05-LIVE", "Doğrusal sönüm, canlı IntegrateMarine",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "Derun UUV",
            "v = v0 exp(-c t / m)",
            "Kuvvet 0; yalnız doğrusal sürükleme. RK2 orta nokta.",
            "m/s",
            "Hız üstel söner.",
            $"vx={ErrorMath.Fmt(state.LinearVelocity.X)} m/s",
            vRef, state.LinearVelocity.X, 5e-4,
            "RK2 doğrusal sönümde dt=0.02 için bağıl hata 5e-4 mertebesinin altında beklenir; Phase 1 2.8e-5 bildirdi.",
            "v0=1 m/s, T=2 s, c=8 N·s/m.",
            ErrorMath.Compare(state.LinearVelocity.X, vRef, 5e-4, 5e-4),
            $"m={m}; c={c}; v0={v0}; T={T}; dt={dt}");

        var damp = new LinearDampingDynamicsModel(new Vec3(c, 0, 0));
        var engine = PlantAdapters.CreateLibraryEngine(profile, damp, dt,
            new RigidBody6DofState(new Vec3(0, 0, -1), Orientation.Zero, new Vec3(v0, 0, 0), Vec3.Zero));
        for (int i = 0; i < n; i++)
            engine.StepStateOnly();
        yield return ExperimentFactory.Make(ctx, "E05-LIB", "Doğrusal sönüm, kütüphane RK4",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "v = v0 exp(-c t / m)",
            "LinearDampingDynamicsModel; gövde hızı.",
            "m/s",
            "RK4 üstel sönümü sıkı tutar.",
            $"vx={ErrorMath.Fmt(engine.CurrentState.LinearVelocityWorldMps.X)}",
            vRef, engine.CurrentState.LinearVelocityWorldMps.X, 1e-6,
            "RK4 dt=0.02 üstel sönümde 1e-6 m/s yeterlidir.",
            "T=2 s.",
            ErrorMath.Compare(engine.CurrentState.LinearVelocityWorldMps.X, vRef, 1e-6, 1e-6),
            $"c={c}; dt={dt}");
    }

    private static IEnumerable<ExperimentRecord> QuadraticDrag(LabContext ctx)
    {
        const double m = 13.5, c2 = 18.0, F = 18.0, T = 8.0, dt = 0.02;
        double vRef = AnalyticReferences.QuadraticDragThrustVelocity(T, m, c2, F);
        var state = ExperimentFactory.Rest(-1.0);
        int n = (int)Math.Round(T / dt);
        for (int i = 0; i < n; i++)
        {
            var loaded = state.ClearForces() with { LinearForce = new Vec3(F, 0, 0) };
            state = loaded.IntegrateMarine(dt, m, new Vec3(1, 1, 1), Vec3.Zero, new Vec3(c2, 0, 0), Vec3.Zero, Vec3.Zero, 50, 720);
        }
        yield return ExperimentFactory.Make(ctx, "E06-LIVE", "Karesel sürükleme + sabit kuvvet",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "generic",
            "v(t) = v_t tanh(c2 v_t t / m), v_t = sqrt(F/c2)",
            "Doğrusal sürükleme 0; v0=0.",
            "m/s",
            "Hız karesel uç hıza yaklaşır.",
            $"vx={ErrorMath.Fmt(state.LinearVelocity.X)}; v_ref={ErrorMath.Fmt(vRef)}; v_t={ErrorMath.Fmt(AnalyticReferences.QuadraticDragTerminalVelocity(F, c2))}",
            vRef, state.LinearVelocity.X, 2e-3,
            "RK2 karesel sürüklemede 8 s sonra 2 mm/s mertebesi beklenir.",
            "F=18 N, c2=18, T=8 s.",
            ErrorMath.Compare(state.LinearVelocity.X, vRef, 2e-3, 2e-3),
            $"m={m}; c2={c2}; F={F}; T={T}; dt={dt}");
    }

    private static IEnumerable<ExperimentRecord> Buoyancy(LabContext ctx)
    {
        var derun = ctx.Derun;
        double fNet = AnalyticReferences.BuoyancyNetForceN(derun.MassKg, derun.DisplacedVolumeM3, derun.FluidDensityKgM3);
        const double dt = 0.02;
        var live = new LivePlant(ctx, derun, ExperimentFactory.Rest(-1.5)).Run(2.0, dt).State;
        double dzLiveRef = AnalyticReferences.IntegrateVerticalDisplacement(2.0, derun.MassKg, fNet, derun.LiveLinearDrag.Z, derun.LiveQuadraticDrag.Z);
        double zLiveRef = -1.5 + dzLiveRef;
        yield return ExperimentFactory.Make(ctx, "E07-LIVE", "Yüzdürme dengesi, canlı Derun",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Derun UUV",
            "F_net = (rho V - m) g; z(T) sürüklemeli bağımsız RK4.",
            "Profil hacmi ve yoğunluğu varsayımdır. Canlı adım artık VehiclePlant'tir.",
            "m",
            "Net kuvvet ile araç 2 s içinde yükselmelidir.",
            $"z={ErrorMath.Fmt(live.Position.Z)} m; vz={ErrorMath.Fmt(live.LinearVelocity.Z)} m/s; z_ref={ErrorMath.Fmt(zLiveRef)} m; F_net_ref={ErrorMath.Fmt(fNet)} N; V={derun.DisplacedVolumeM3} m^3 (JSON, ölçüm değil)",
            zLiveRef, live.Position.Z, 0.03,
            "2 s yükselişte 3 cm yöntem payıdır. Beklenen değer bağımsız hidrostatik+sürükleme yörüngesidir.",
            "z=-1.5 m, itki 0, 2 s.",
            ErrorMath.Compare(live.Position.Z, zLiveRef, 0.03, 0.05),
            $"m={derun.MassKg}; V={derun.DisplacedVolumeM3}; rho={derun.FluidDensityKgM3}; sidecarBuoy={derun.UsedSidecarBuoyancy}",
            "NEPTUNE-002");

        var marine = PlantAdapters.MarineModel(derun, OceanEnvironmentField.CalmFreshwater, gravity: true);
        var engine = PlantAdapters.CreateLibraryEngine(derun, marine, dt,
            new RigidBody6DofState(new Vec3(0, 0, -1.5), Orientation.Zero, Vec3.Zero, Vec3.Zero));
        var wrench = marine.ComputeWrench(new DynamicsEvaluationContext(
            engine.CurrentState, PlantAdapters.LibraryParameters(derun), null, Wrench6Dof.Zero, 0, 0));
        yield return ExperimentFactory.Make(ctx, "E07-LIB", "Yüzdürme net kuvveti, kütüphane MarineHydrodynamicsModel",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "F_z = -m g + rho V g",
            "Tam batmış; sakin su. Hacim profil JSON'dan, ölçüm değil.",
            "N",
            "Kütüphane net dikey kuvveti analitik hidrostatikle aynıdır.",
            $"Fz={ErrorMath.Fmt(wrench.ForceWorldN.Z)} N",
            fNet, wrench.ForceWorldN.Z, 1e-6,
            "Cebirsel hidrostatik 1e-6 N içinde kalmalıdır.",
            "Tam batık, dalga yok.",
            ErrorMath.Compare(wrench.ForceWorldN.Z, fNet, 1e-6, 1e-6),
            $"V={derun.DisplacedVolumeM3}; rho={derun.FluidDensityKgM3}");
    }

    private static IEnumerable<ExperimentRecord> HydrostaticRestoring(LabContext ctx)
    {
        var derun = ctx.Derun;
        double gm = derun.CenterOfBuoyancyM.Z - derun.CenterOfMassM.Z;
        double heel = 12.0 * Math.PI / 180.0;
        double tauRef = AnalyticReferences.HydrostaticRestoringMomentNm(derun.FluidDensityKgM3, derun.DisplacedVolumeM3, gm, heel);
        // A difference quotient gives the moment only while the step is short against I / c: over a step h the damping c takes c h / (2 I) of it, 13 % at 0.02 s.
        const double first = 0.0005;
        var live0 = ExperimentFactory.Rest(-1.5, new Orientation(12.0, 0.0, 0.0));
        var live = new LivePlant(ctx, derun, live0).Run(first, first).State;
        double omega0 = live0.AngularVelocity.X * Math.PI / 180.0;
        double omega1 = live.AngularVelocity.X * Math.PI / 180.0;
        double tauInferred = derun.InertiaKgM2.X * (omega1 - omega0) / first;
        yield return ExperimentFactory.Make(ctx, "E08-LIVE", "Hidrostatik doğrultma, canlı Derun",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Derun UUV",
            "tau = -rho V g GM sin(phi); ölçülen moment I * delta(omega) / dt.",
            "GM = CoB_z - CoM_z profil geometrisidir, ölçülmüş GM değildir.",
            "N·m",
            "12 deg roll ilk adımda doğrultma momenti üretmelidir.",
            $"tau_inferred={ErrorMath.Fmt(tauInferred)} N·m; tau_ref={ErrorMath.Fmt(tauRef)} N·m; roll={ErrorMath.Fmt(live.Orientation.RollDeg)} deg; GM_profile={ErrorMath.Fmt(gm)} m",
            tauRef, tauInferred, 0.05,
            "İlk adım sonlu farkı 0.05 N·m içinde referansa oturmalıdır. Sıfır moment, doğrultmanın yokluğudur.",
            "roll0=12 deg, itki/moment 0, dt=0.0005.",
            ErrorMath.Compare(tauInferred, tauRef, 0.05, 0.1),
            "roll0=12 deg; dt=0.0005",
            "NEPTUNE-002");

        var marine = PlantAdapters.MarineModel(derun, OceanEnvironmentField.CalmFreshwater);
        var state = new RigidBody6DofState(new Vec3(0, 0, -1.5), new Orientation(12.0, 0, 0), Vec3.Zero, Vec3.Zero);
        var wrench = marine.ComputeWrench(new DynamicsEvaluationContext(
            state, PlantAdapters.LibraryParameters(derun), null, Wrench6Dof.Zero, 0, 0));
        yield return ExperimentFactory.Make(ctx, "E08-LIB", "Hidrostatik doğrultma momenti, kütüphane",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "tau_body = (r_CoB - r_CoM) x (R^T F_b)",
            "Küçük açı yaklaşımı ile karşılaştırılır; model tam çapraz çarpım kullanır.",
            "N·m",
            "Roll momenti doğrultucu işaret taşır.",
            $"tau_x={ErrorMath.Fmt(wrench.TorqueBodyNm.X)} N·m; small-angle ref={ErrorMath.Fmt(tauRef)}",
            tauRef, wrench.TorqueBodyNm.X, 0.15,
            "12 deg'de sin yaklaşımı ile tam çapraz çarpım 0.15 N·m içinde kalmalıdır.",
            "Tam batık, yaw=pitch=0.",
            Math.Sign(wrench.TorqueBodyNm.X) == Math.Sign(tauRef) && Math.Abs(wrench.TorqueBodyNm.X) > 0.1
                ? ErrorMath.Compare(wrench.TorqueBodyNm.X, tauRef, 0.15, 0.2)
                : Outcome.Fail,
            $"GM_profile={gm}; heel=12 deg");
    }

    private static IEnumerable<ExperimentRecord> RelativeCurrent(LabContext ctx)
    {
        var mavera = ctx.Mavera;
        const double U = 0.4;
        var state = ExperimentFactory.Rest(0.0, vel: new Vec3(U, 0, 0));
        var stream = new PlantSurroundings { FlowWorldMps = new Vec3(U, 0, 0) };
        var drifting = new LivePlant(ctx, mavera, state, stream).Run(0.02, 0.02);
        var (force, next) = (drifting.Last.DragWorldN, drifting.State);
        double ax = (next.LinearVelocity.X - U) / 0.02;
        yield return ExperimentFactory.Make(ctx, "E09-LIVE", "Bağıl akıntı, canlı Runtime kuvveti",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Mavera USV",
            "v = U iken F_drag(v - U) = 0",
            "Canlı gövde suya göre hızla sürüklenir.",
            "m/s^2",
            "Araç akıntıyla birlikte giderken ivme ~0 olmalıdır.",
            $"drag Fx={ErrorMath.Fmt(force.X)} N; ax={ErrorMath.Fmt(ax)} m/s^2; vx={ErrorMath.Fmt(next.LinearVelocity.X)}",
            0.0, ax, 1e-3,
            "Bağıl yasa 1e-3 m/s^2 içinde sıfır ivme ister.",
            "U=0.4 m/s doğu, yaw=0.",
            Math.Abs(ax) <= 1e-3 ? Outcome.Pass : Outcome.Fail,
            $"U={U}; DlinX={mavera.LiveLinearDrag.X}; DquadX={mavera.LiveQuadraticDrag.X}",
            "NEPTUNE-007");

        var rest = ExperimentFactory.Rest(0.0);
        var liveForce = new LivePlant(ctx, mavera, rest, stream).Run(0.02, 0.02).Last.InitialForceWorldN;
        double relativeQuad = mavera.LiveLinearDrag.X * U + mavera.LiveQuadraticDrag.X * U * U;
        yield return ExperimentFactory.Make(ctx, "E09-LIVE-QUAD", "Duran araçta karesel bağıl akıntı",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Mavera USV",
            "F = c1 U + c2 U |U|",
            "Canlı gövdenin ilk andaki kuvveti.",
            "N",
            "Duran araçta bağıl sürükleme karesel terimi de içermelidir.",
            $"F_live={ErrorMath.Fmt(liveForce.X)} N; F_relative={ErrorMath.Fmt(relativeQuad)} N",
            relativeQuad, liveForce.X, 0.05,
            "Karesel terim Mavera için c2 U^2 = 11.8*0.16 ≈ 1.89 N'dur; 0.05 N tolerans bunu gizlemez.",
            "v=0, U=0.4 m/s.",
            ErrorMath.Compare(liveForce.X, relativeQuad, 0.05, 0.02),
            $"U={U}",
            "NEPTUNE-007");

        var derunCurrent = ctx.Derun;
        var env = new OceanEnvironmentField(uniformCurrentWorldMps: new Vec3(U, 0, 0), fluidDensityKgM3: derunCurrent.FluidDensityKgM3);
        var marine = PlantAdapters.MarineModel(derunCurrent, env, gravity: true);
        var libState = new RigidBody6DofState(new Vec3(0, 0, -1.5), Orientation.Zero, new Vec3(U, 0, 0), Vec3.Zero);
        var wrench = marine.ComputeWrench(new DynamicsEvaluationContext(
            libState, PlantAdapters.LibraryParameters(derunCurrent), null, Wrench6Dof.Zero, 0, 0));
        double fHydro = AnalyticReferences.BuoyancyNetForceN(derunCurrent.MassKg, derunCurrent.DisplacedVolumeM3, derunCurrent.FluidDensityKgM3);
        yield return ExperimentFactory.Make(ctx, "E09-LIB", "Bağıl akıntı, kütüphane MarineHydrodynamicsModel",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "v = U iken yatay sürükleme 0; dikey kuvvet hidrostatik kalır.",
            "Derun z=-1.5 m'de tam batıktır. Mavera z=0 yarı batık olduğu için bu deneye alınmadı.",
            "N",
            "Kütüphane bağıl hız kullanır; Fx ~ 0.",
            $"Fx={ErrorMath.Fmt(wrench.ForceWorldN.X)} N; Fz={ErrorMath.Fmt(wrench.ForceWorldN.Z)} N; Fz_hydro={ErrorMath.Fmt(fHydro)}",
            0.0, wrench.ForceWorldN.X, 1e-6,
            "Bağıl hız sıfırken yatay kuvvet yuvarlama düzeyinde kalmalıdır.",
            "U=0.4 m/s, z=-1.5 m.",
            ErrorMath.Compare(wrench.ForceWorldN.X, 0.0, 1e-6, 1e-6),
            $"U={U}");
    }

    private static IEnumerable<ExperimentRecord> Energy(LabContext ctx)
    {
        var state = ExperimentFactory.Rest(omegaDeg: new Vec3(30, -10, 40));
        double ke0 = RotationalKe(state, new Vec3(1.2, 1.5, 1.8));
        for (int i = 0; i < 1000; i++)
            state = PlantAdapters.IntegrateAdvanced(state, 10.0, new Vec3(1.2, 1.5, 1.8), Vec3.Zero, Vec3.Zero, 0.02);
        double ke1 = RotationalKe(state, new Vec3(1.2, 1.5, 1.8));
        double rel = Math.Abs(ke1 - ke0) / ke0;
        yield return ExperimentFactory.Make(ctx, "E10-LIVE", "Enerji korunumu, canlı IntegrateAdvanced",
            PlantKind.LiveCoreIntegrator, CheckKind.KnownDefect, "generic rigid body",
            "Torksuz rijit cisimde dönme kinetik enerjisi korunur.",
            "Jiroskopik terim açık; sönüm yok. Yarı-örtük Euler enerjiyi korumaz.",
            "J",
            "20 s sonra bağıl enerji değişimi sayısal yöntem mertebesinde kalmalıdır; büyük sapma kusurdur.",
            $"KE0={ErrorMath.Fmt(ke0)} J; KE1={ErrorMath.Fmt(ke1)} J; rel={ErrorMath.Fmt(rel)}",
            ke0, ke1, 1e-4,
            "Korunum için 1e-4 bağıl sapma üst sınırıdır. Phase 1 ~7.9e-3 bildirdi.",
            "dt=0.02, 20 s, omega=(30,-10,40) deg/s.",
            rel <= 1e-4 ? Outcome.Pass : Outcome.Fail,
            "I=(1.2,1.5,1.8); m=10",
            "NEPTUNE-001");

        var profile = ctx.Derun;
        var engine = PlantAdapters.CreateLibraryEngine(profile, ExternalWrenchOnlyDynamicsModel.Instance, 0.01,
            new RigidBody6DofState(Vec3.Zero, Orientation.Zero, Vec3.Zero, new Vec3(30, -10, 40) * (Math.PI / 180.0)));
        double keLib0 = engine.CurrentState.RotationalKineticEnergyJ(InertiaTensor3x3.FromDiagonal(PlantAdapters.ToVec(profile.InertiaKgM2)));
        for (int i = 0; i < 2000; i++)
            engine.StepStateOnly();
        double keLib1 = engine.CurrentState.RotationalKineticEnergyJ(InertiaTensor3x3.FromDiagonal(PlantAdapters.ToVec(profile.InertiaKgM2)));
        double relLib = Math.Abs(keLib1 - keLib0) / Math.Max(keLib0, 1e-15);
        yield return ExperimentFactory.Make(ctx, "E10-LIB", "Enerji korunumu, kütüphane RK4",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "Torksuz dönme enerjisi korunur.",
            "RK4 + quaternion normalize.",
            "J",
            "RK4 enerjiyi canlı Euler'den daha iyi korur; yine de tam simplektik değildir.",
            $"KE0={ErrorMath.Fmt(keLib0)}; KE1={ErrorMath.Fmt(keLib1)}; rel={ErrorMath.Fmt(relLib)}",
            keLib0, keLib1, 5e-3,
            "20 s RK4 için 5e-3 bağıl sapma kabul; daha sıkı sınır yöntem hatasını gizlemeden raporlanır.",
            "dt=0.01 s, 20 s.",
            relLib <= 5e-3 ? Outcome.Pass : Outcome.Fail,
            "RK4 dt=0.01");
    }

    private static IEnumerable<ExperimentRecord> Momentum(LabContext ctx)
    {
        var state = ExperimentFactory.Rest(vel: new Vec3(0.7, -0.2, 0.1));
        var p0 = state.LinearVelocity;
        for (int i = 0; i < 100; i++)
            state = PlantAdapters.IntegrateAdvanced(state, 13.5, new Vec3(1, 1, 1), Vec3.Zero, Vec3.Zero, 0.02);
        double dp = (state.LinearVelocity - p0).Length;
        yield return ExperimentFactory.Make(ctx, "E11-LIVE", "Momentum korunumu, canlı IntegrateAdvanced",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "generic",
            "Dış kuvvet yokken p = m v sabittir.",
            "Tek cisim; çarpışma yok.",
            "m/s",
            "Hız değişmez.",
            $"|dv|={ErrorMath.Fmt(dp)}",
            0.0, dp, 1e-12,
            "Kuvvetsiz adım hızı bit düzeyine yakın korur.",
            "2 s, dt=0.02.",
            ErrorMath.Compare(dp, 0.0, 1e-12, 1e-12),
            "v0=(0.7,-0.2,0.1)");

        var engine = PlantAdapters.CreateLibraryEngine(ctx.Derun, ExternalWrenchOnlyDynamicsModel.Instance, 0.02,
            new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(0.7, -0.2, 0.1), Vec3.Zero));
        for (int i = 0; i < 100; i++)
            engine.StepStateOnly();
        double dpLib = (engine.CurrentState.LinearVelocityWorldMps - new Vec3(0.7, -0.2, 0.1)).Length;
        yield return ExperimentFactory.Make(ctx, "E11-LIB", "Momentum korunumu, kütüphane RK4",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "Dış kuvvet yokken hız sabittir.",
            "ExternalWrenchOnly.",
            "m/s",
            "RK4 hızı korur.",
            $"|dv|={ErrorMath.Fmt(dpLib)}",
            0.0, dpLib, 1e-12,
            "Kuvvetsiz RK4 yuvarlama düzeyindedir.",
            "2 s.",
            ErrorMath.Compare(dpLib, 0.0, 1e-12, 1e-12),
            "RK4");
    }

    private static IEnumerable<ExperimentRecord> Quaternion(LabContext ctx)
    {
        var rng = new Random(ctx.Seed);
        var omega = new Vec3(10 + 30 * rng.NextDouble(), -20 + 40 * rng.NextDouble(), 15 + 30 * rng.NextDouble());
        var state = ExperimentFactory.Rest(omegaDeg: omega);
        double maxDev = 0;
        for (int i = 0; i < 500; i++)
        {
            state = PlantAdapters.IntegrateAdvanced(state, 10, new Vec3(1.2, 1.5, 1.8), Vec3.Zero, Vec3.Zero, 0.02);
            maxDev = Math.Max(maxDev, Math.Abs(PlantAdapters.QuaternionNorm(state.Orientation) - 1.0));
        }
        yield return ExperimentFactory.Make(ctx, "E12-LIVE", "Quaternion normalizasyonu, canlı Orientation",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "generic",
            "|q| = 1",
            "Her Combine sonrası Orientation kurucusu normalize eder.",
            "1",
            "Norm 1 kalır.",
            $"max | |q|-1 | = {ErrorMath.Fmt(maxDev)}",
            0.0, maxDev, 1e-12,
            "IEEE-754 normalize sonrası 1e-12 yeterlidir.",
            "10 s, dt=0.02.",
            ErrorMath.Compare(maxDev, 0.0, 1e-12, 1e-12),
            $"seed={ctx.Seed}; omegaDeg=({ErrorMath.Fmt(omega.X)},{ErrorMath.Fmt(omega.Y)},{ErrorMath.Fmt(omega.Z)}); 500 steps");

        var engine = PlantAdapters.CreateLibraryEngine(ctx.Derun, ExternalWrenchOnlyDynamicsModel.Instance, 0.02,
            new RigidBody6DofState(Vec3.Zero, Orientation.Zero, Vec3.Zero, new Vec3(0.4, 0.2, 0.7)));
        double maxLib = 0;
        for (int i = 0; i < 500; i++)
        {
            engine.StepStateOnly();
            maxLib = Math.Max(maxLib, Math.Abs(PlantAdapters.QuaternionNorm(engine.CurrentState.Orientation) - 1.0));
        }
        yield return ExperimentFactory.Make(ctx, "E12-LIB", "Quaternion normalizasyonu, kütüphane RK4",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "|q| = 1",
            "RK4 her adımda normalize eder.",
            "1",
            "Norm 1 kalır.",
            $"max | |q|-1 | = {ErrorMath.Fmt(maxLib)}",
            0.0, maxLib, 1e-12,
            "Aynı sayısal gerekçe.",
            "10 s.",
            ErrorMath.Compare(maxLib, 0.0, 1e-12, 1e-12),
            "RK4 500 steps");
    }

    private static IEnumerable<ExperimentRecord> FrameRoundTrip(LabContext ctx)
    {
        var rng = new Random(ctx.Seed ^ 0x5f3759df);
        double maxErr = 0;
        Orientation o = Orientation.Zero;
        Vec3 v = Vec3.Zero;
        for (int i = 0; i < 16; i++)
        {
            o = new Orientation(rng.NextDouble() * 40 - 20, rng.NextDouble() * 30 - 15, rng.NextDouble() * 360 - 180);
            v = new Vec3(rng.NextDouble() * 4 - 2, rng.NextDouble() * 4 - 2, rng.NextDouble() * 4 - 2);
            maxErr = Math.Max(maxErr, (o.WorldToBody(o.BodyToWorld(v)) - v).Length);
        }
        double err = maxErr;
        yield return ExperimentFactory.Make(ctx, "E13-CORE", "Çerçeve dönüşümü gidiş-dönüş",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "Orientation",
            "R^T R v = v",
            "Sağ-el quaternion. RightWorld adı +Y'yi gövde +Y olarak döndürür; etiket tartışması ayrıdır.",
            "m/s",
            "Gidiş-dönüş kimliktir.",
            $"max|err|={ErrorMath.Fmt(err)} over 16 seeded samples; last RightWorld={o.RightWorld}",
            0.0, err, 1e-12,
            "Birim quaternion dönüşümü 1e-12 içinde kimliktir.",
            $"seed={ctx.Seed}; 16 random orientations.",
            ErrorMath.Compare(err, 0.0, 1e-12, 1e-12),
            $"seed={ctx.Seed}; Orientation.BodyToWorld/WorldToBody",
            "NEPTUNE-004");

        var yaw90 = new Orientation(0, 0, 90);
        var fwd = yaw90.ForwardWorld;
        yield return ExperimentFactory.Make(ctx, "E13-YAW", "Yaw +90 deg ileri eksen",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "Orientation",
            "Yaw +90 deg: +X -> +Y",
            "Sağ-el, Z yukarı.",
            "1",
            "İleri eksen +Y olur.",
            $"ForwardWorld={fwd}",
            1.0, fwd.Y, 1e-12,
            "Analitik dönüş 1e-12.",
            "roll=pitch=0.",
            ErrorMath.Compare(fwd.Y, 1.0, 1e-12, 1e-12) == Outcome.Pass && Math.Abs(fwd.X) < 1e-12 ? Outcome.Pass : Outcome.Fail,
            "yaw=90");
    }

    private static IEnumerable<ExperimentRecord> IntegrationConvergenceProbe(LabContext ctx)
    {
        const double F = 18.0, m = 13.5, T = 1.0;
        double xRef = AnalyticReferences.ConstantForcePosition(F, m, T);
        double[] dts = { 0.04, 0.02, 0.01, 0.005 };
        double prevErr = double.NaN;
        double lastOrder = double.NaN;
        foreach (double dt in dts)
        {
            var state = ExperimentFactory.Rest(-1);
            int n = (int)Math.Round(T / dt);
            for (int i = 0; i < n; i++)
                state = PlantAdapters.IntegrateMarine(state, ctx.Derun, new Vec3(F, 0, 0), Vec3.Zero, dt, zeroDrag: true, maxSpeed: 50);
            double err = Math.Abs(state.Position.X - xRef);
            if (!double.IsNaN(prevErr))
                lastOrder = AnalyticReferences.ObservedOrder(prevErr, err);
            prevErr = err;
        }
        yield return ExperimentFactory.Make(ctx, "E14-LIVE", "Sayısal integrasyon yakınsaması, canlı konum",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "Derun UUV",
            "Yarı-örtük Euler konum hatası O(dt)",
            "Sürükleme 0. Dört dt: 0.04, 0.02, 0.01, 0.005.",
            "1",
            "Gözlenen mertebe ~1 olmalıdır.",
            $"observed order (last halving)={ErrorMath.Fmt(lastOrder)}",
            1.0, lastOrder, 0.15,
            "Birinci mertebe yöntem için 0.85-1.15 beklenir; 0.15 mutlak mertebe payı.",
            "T=1 s, F=18 N.",
            ErrorMath.Compare(lastOrder, 1.0, 0.15, 0.15),
            "dt=0.04/0.02/0.01/0.005");

        prevErr = double.NaN;
        lastOrder = double.NaN;
        foreach (double dt in dts)
        {
            var engine = PlantAdapters.CreateLibraryEngine(ctx.Derun, ExternalWrenchOnlyDynamicsModel.Instance, dt,
                new RigidBody6DofState(new Vec3(0, 0, -1), Orientation.Zero, Vec3.Zero, Vec3.Zero));
            int n = (int)Math.Round(T / dt);
            for (int i = 0; i < n; i++)
                engine.StepStateOnly(new Wrench6Dof(new Vec3(F, 0, 0), Vec3.Zero));
            double err = Math.Abs(engine.CurrentState.PositionWorldM.X - xRef);
            if (!double.IsNaN(prevErr) && err > 0 && prevErr > 0)
                lastOrder = AnalyticReferences.ObservedOrder(prevErr, err);
            prevErr = err;
        }
        const double mLd = 13.5, cLd = 8.0, v0Ld = 1.0, Tld = 2.0;
        double vLdRef = AnalyticReferences.LinearDragVelocity(Tld, mLd, cLd, 0.0, v0Ld);
        prevErr = double.NaN;
        lastOrder = double.NaN;
        var dampLib = new LinearDampingDynamicsModel(new Vec3(cLd, 0, 0));
        foreach (double dt in dts)
        {
            var engineLd = PlantAdapters.CreateLibraryEngine(ctx.Derun, dampLib, dt,
                new RigidBody6DofState(new Vec3(0, 0, -1), Orientation.Zero, new Vec3(v0Ld, 0, 0), Vec3.Zero));
            int nLd = (int)Math.Round(Tld / dt);
            for (int i = 0; i < nLd; i++)
                engineLd.StepStateOnly();
            double err = Math.Abs(engineLd.CurrentState.LinearVelocityWorldMps.X - vLdRef);
            if (!double.IsNaN(prevErr) && prevErr > 1e-12 && err > 1e-12)
                lastOrder = AnalyticReferences.ObservedOrder(prevErr, err);
            prevErr = err;
        }
        yield return ExperimentFactory.Make(ctx, "E14-LIB", "Sayısal integrasyon yakınsaması, kütüphane RK4",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Derun UUV",
            "Doğrusal sönümde RK4 gözlenen mertebesi 4 olmalıdır. v = v0 exp(-c t / m).",
            "Polinom olmayan üstel sönüm. Dört dt: 0.04, 0.02, 0.01, 0.005. Yuvarlama tabanındaki mertebe tanımsızdır.",
            "1",
            "Son yarılamada gözlenen mertebe ~4 olur.",
            $"last observed order={ErrorMath.Fmt(lastOrder)}; finest abs error={ErrorMath.Fmt(prevErr)}",
            4.0, lastOrder, 0.4,
            "RK4 için 3.6-4.4 beklenir; 0.4 mutlak mertebe payıdır.",
            "T=2 s, c=8, v0=1.",
            ErrorMath.Compare(lastOrder, 4.0, 0.4, 0.1),
            "RK4 linear drag four dts");
    }

    private static IEnumerable<ExperimentRecord> TimestepSensitivity(LabContext ctx)
    {
        // Zero-drag ARAZI: live drag disabled. dt=0.10 should be clamped by IntegrateAdvanced MaxTimeStep=0.05 when subSteps=1.
        var arazi = ctx.Arazi;
        var one = PlantAdapters.IntegrateMarine(
            ExperimentFactory.Rest(vel: new Vec3(0.3, 0, 0)),
            arazi, new Vec3(10, 0, 0), Vec3.Zero, 0.10, maxSpeed: 50);
        var sliced = ExperimentFactory.Rest(vel: new Vec3(0.3, 0, 0));
        for (int i = 0; i < 10; i++)
            sliced = PlantAdapters.IntegrateMarine(sliced, arazi, new Vec3(10, 0, 0), Vec3.Zero, 0.01, maxSpeed: 50);
        yield return ExperimentFactory.Make(ctx, "E15-LIVE-ARAZI", "Zaman adımı duyarlılığı, ARAZI dt=0.10",
            PlantKind.LiveCoreIntegrator, CheckKind.KnownDefect, "ARAZI UGV",
            "İstenen dt kadar fizik zamanı ilerlemelidir.",
            "ARAZI canlı sürüklemesi kapalıdır; subSteps=1. IntegrateAdvanced dt>0.05 ise 0.05'e kırpar.",
            "m/s",
            "dt=0.10 tek adım, 10 x 0.01 s ile aynı hızı vermelidir.",
            $"vx_dt0.10={ErrorMath.Fmt(one.LinearVelocity.X)}; vx_sliced={ErrorMath.Fmt(sliced.LinearVelocity.X)}; liveDragX={arazi.LiveLinearDrag.X}",
            sliced.LinearVelocity.X, one.LinearVelocity.X, 1e-6,
            "Kırpma yoksa hızlar 1e-6 içinde çakışır. Sapma NEPTUNE-003'tür.",
            "dt=0.10 vs 10*0.01, F=10 N, v0=0.3.",
            ErrorMath.Compare(one.LinearVelocity.X, sliced.LinearVelocity.X, 1e-6, 1e-6),
            "ARAZI enableHydrodynamicDrag=false",
            "NEPTUNE-003");

        var derun = ctx.Derun;
        var dOne = PlantAdapters.IntegrateMarine(
            ExperimentFactory.Rest(-1, vel: new Vec3(0.3, 0, 0)),
            derun, new Vec3(10, 0, 0), Vec3.Zero, 0.10, maxSpeed: 50);
        var dSlice = ExperimentFactory.Rest(-1, vel: new Vec3(0.3, 0, 0));
        for (int i = 0; i < 10; i++)
            dSlice = PlantAdapters.IntegrateMarine(dSlice, derun, new Vec3(10, 0, 0), Vec3.Zero, 0.01, maxSpeed: 50);
        yield return ExperimentFactory.Make(ctx, "E15-LIVE-DERUN", "Zaman adımı duyarlılığı, Derun dt=0.10",
            PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, "Derun UUV",
            "Sert sürüklemede alt adım açılır; toplam süre korunmalıdır.",
            "Derun canlı sürüklemesi alt adımı açar.",
            "m/s",
            "dt=0.10 ile dilimli ilerleme yakın olmalıdır; kırpma beklenmez.",
            $"vx_dt0.10={ErrorMath.Fmt(dOne.LinearVelocity.X)}; vx_sliced={ErrorMath.Fmt(dSlice.LinearVelocity.X)}",
            dSlice.LinearVelocity.X, dOne.LinearVelocity.X, 5e-3,
            "Alt adım farkı 5 mm/s içinde kalabilir; 0.05 s kırpması çok daha büyük sapma üretir.",
            "dt=0.10.",
            ErrorMath.Compare(dOne.LinearVelocity.X, dSlice.LinearVelocity.X, 5e-3, 0.02),
            "Derun live drag on");

        // mass floor 0.5 kg
        var light = ExperimentFactory.Rest();
        light = PlantAdapters.IntegrateAdvanced(light, 0.5, new Vec3(1, 1, 1), new Vec3(1, 0, 0), Vec3.Zero, 0.02);
        double vExpected = AnalyticReferences.ConstantForceVelocity(1.0, 0.5, 0.02);
        yield return ExperimentFactory.Make(ctx, "E15-MASS-FLOOR", "Kütle tabanı 1 kg",
            PlantKind.LiveCoreIntegrator, CheckKind.KnownDefect, "generic",
            "a = F / m",
            "IntegrateAdvanced invMass = 1/max(mass, 1).",
            "m/s",
            "0.5 kg, 1 N, 0.02 s -> 0.040 m/s. Taban 1 kg ise 0.020 m/s.",
            $"vx={ErrorMath.Fmt(light.LinearVelocity.X)}; expected={ErrorMath.Fmt(vExpected)}",
            vExpected, light.LinearVelocity.X, 1e-12,
            "Kütle tabanı yoksa hız tam 0.04 olur.",
            "Mevcut profiller 2.4 kg üzerindedir; kusur yine de durur.",
            ErrorMath.Compare(light.LinearVelocity.X, vExpected, 1e-12, 1e-12),
            "m=0.5 kg; F=1 N; dt=0.02",
            "NEPTUNE-016");
    }

    private static IEnumerable<ExperimentRecord> WindForce(LabContext ctx)
    {
        var quad = ctx.Quad;
        var hover = AerialFlightPhysics.ComputeHoverThrustN(quad.MassKg);
        var forceStill = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(
            new Vec3(0, 0, hover), Orientation.Zero, Vec3.Zero, quad.MassKg, PlantAdapters.ToVec(quad.LinearDrag));
        yield return ExperimentFactory.Make(ctx, "E16-LIVE-HOVER-F", "Rüzgârsız hover net kuvvet",
            PlantKind.LiveFamilyPhysics, CheckKind.PlantValidation, "Quad UAV",
            "T = m g iken net kuvvet 0",
            "Hız 0; rüzgâr girdisi AerialFlightPhysics imzasında yoktur.",
            "N",
            "Hover itkisi ağırlığı karşılar.",
            $"Fz={ErrorMath.Fmt(forceStill.Z)} N; T={ErrorMath.Fmt(hover)} N",
            0.0, forceStill.Z, 1e-9,
            "Cebirsel hover 1e-9 N.",
            "Duruş, seviye.",
            ErrorMath.Compare(forceStill.Z, 0.0, 1e-9, 1e-9),
            $"m={quad.MassKg}");

        bool windArg = RuntimeProbe.AerialFlightHasWindArgument(ctx.HydronomRoot);
        if (!windArg)
        {
            yield return ExperimentFactory.Make(ctx, "E16-LIVE-GROUNDSPD", "Canlı hava sürüklemesi rüzgâra göre",
                PlantKind.LiveFamilyPhysics, CheckKind.KnownDefect, "Quad UAV",
                "Sürükleme v - v_wind ile hesaplanır.",
                "Ağaç kaynağı AerialFlightPhysics.ApplyGravityAndAerodynamicDrag imzasında rüzgâr argümanı yoktur. Bu, kaynak incelemesidir; sonuç sabit yazılmaz.",
                "N",
                "Rüzgâr bağıl hızı canlı hava yasasında ölçülebilir olmalıdır.",
                "wind-relative drag unmeasured; AerialFlightPhysics signature has no wind argument",
                null, null, 0,
                "Özellik yoksa değer uydurulmaz.",
                "Quad canlı hava yardımcısı.",
                Outcome.Absent,
                "source inspection of AerialFlightPhysics.cs",
                "NEPTUNE-015");
        }
        else
        {
            var with = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(new Vec3(0, 0, hover), Orientation.Zero, new Vec3(4, 0, 0), quad.MassKg, PlantAdapters.ToVec(quad.LinearDrag), new Vec3(4, 0, 0));
            var calm = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(new Vec3(0, 0, hover), Orientation.Zero, new Vec3(4, 0, 0), quad.MassKg, PlantAdapters.ToVec(quad.LinearDrag));
            var body = new LivePlant(ctx, quad, ExperimentFactory.Rest(20, vel: new Vec3(4, 0, 0)), new() { FlowWorldMps = new Vec3(4, 0, 0) }).Run(0.02, 0.02, new Vec3(0, 0, hover)).Last;
            double measured = Math.Max(Math.Abs(with.X), Math.Abs(body.DragWorldN.X));
            yield return ExperimentFactory.Make(ctx, "E16-LIVE-GROUNDSPD", "Canlı hava sürüklemesi rüzgâra göre",
                PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Quad UAV",
                "Sürükleme v - v_wind ile hesaplanır.",
                "Araç ve hava 4 m/s ile birlikte gider; ayrıca aynı hız durgun havada.",
                "N",
                "Rüzgârla birlikte giden araçta sürükleme 0'dır; durgun havada 0 değildir.",
                $"Fx_wind=v: {ErrorMath.Fmt(with.X)} N, canlı gövde {ErrorMath.Fmt(body.DragWorldN.X)} N; Fx_calm={ErrorMath.Fmt(calm.X)} N",
                0.0, measured, 1e-6,
                "Bağıl hız 0 iken kuvvet yuvarlama düzeyindedir.",
                "Yer hızı 4 m/s, rüzgâr 4 ve 0 m/s.",
                Math.Abs(calm.X) > 1e-6 ? ErrorMath.Compare(measured, 0, 1e-6, 0) : Outcome.Fail,
                "AerialFlightPhysics and VehiclePlant",
                "NEPTUNE-015");
        }

        var spec = BuildDemiragSpec();
        var vtol = new VtolAerialDynamicsModel(spec);
        var east = new RigidBody6DofState(new Vec3(0, 0, 20), Orientation.Zero, new Vec3(8, 0, 0), Vec3.Zero);
        var north = new RigidBody6DofState(new Vec3(0, 0, 20), new Orientation(0, 0, 90), new Vec3(0, 8, 0), Vec3.Zero);
        var we = vtol.ComputeWrench(east, Vec3.Zero, spec.MassKg * AnalyticReferences.StandardGravityMps2, 0, 0, Vec3.Zero, VtolAerodynamicRegime.Hover);
        var wn = vtol.ComputeWrench(north, Vec3.Zero, spec.MassKg * AnalyticReferences.StandardGravityMps2, 0, 0, Vec3.Zero, VtolAerodynamicRegime.Hover);
        double dF = Math.Abs(we.WrenchWorld.ForceWorldN.Length - wn.WrenchWorld.ForceWorldN.Length);
        yield return ExperimentFactory.Make(ctx, "E16-LIB-VTOL", "VTOL sürükleme yön bağımsızlığı, kütüphane",
            PlantKind.SimulationLibrary, CheckKind.KnownDefect, "Demirag VTOL",
            "Aynı hava hızında |F| yönelimden bağımsızdır.",
            "Hover itkisi; rüzgâr 0; 8 m/s doğu ve kuzey.",
            "N",
            "Main kütüphane sürüklemeyi dünya hızına uygularsa |F| değişir. P04 gövde hızına alır.",
            $"|F|_east={ErrorMath.Fmt(we.WrenchWorld.ForceWorldN.Length)}; |F|_north={ErrorMath.Fmt(wn.WrenchWorld.ForceWorldN.Length)}; dF={ErrorMath.Fmt(dF)}",
            0.0, dF, 1e-6,
            "İzotrop olmayan gövde için bile aynı gövde-ileri uçuşta |F| aynı kalmalıdır.",
            "8 m/s, hover.",
            ErrorMath.Compare(dF, 0.0, 1e-6, 1e-6),
            "VtolAerialDynamicsModel; not on live Runtime path",
            "NEPTUNE-012");
    }

    private static IEnumerable<ExperimentRecord> SailApparentWind(LabContext ctx)
    {
        var spec = BuildYelkinSpec(ctx.Yelkin);
        var model = new SailboatDynamicsModel(spec);
        var still = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, Vec3.Zero, Vec3.Zero);
        var zero = model.ComputeWrench(still, Vec3.Zero, 40, 0);
        yield return ExperimentFactory.Make(ctx, "E17-ZERO", "Sıfır rüzgârda yelken itkisi",
            PlantKind.LiveFamilyPhysics, CheckKind.PlantValidation, "Yelkin sailboat",
            "Gerçek rüzgâr 0 ise tahrik 0",
            "Yardımcı motor yok.",
            "N",
            "Sıfır rüzgârda kuvvet sıfırdır.",
            $"|F|={ErrorMath.Fmt(zero.WrenchWorld.ForceWorldN.Length)}",
            0.0, zero.WrenchWorld.ForceWorldN.Length, 1e-12,
            "Model sözleşmesi kesin sıfırdır.",
            "Duruş.",
            ErrorMath.Compare(zero.WrenchWorld.ForceWorldN.Length, 0.0, 1e-12, 1e-12),
            "true wind 0");

        var wind = new Vec3(0, -6, 0);
        var boat = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(1.5, 0, 0), Vec3.Zero);
        var eval = model.ComputeWrench(boat, wind, 40, 0);
        double appRef = AnalyticReferences.ApparentWindSpeed(wind.X, wind.Y, 1.5, 0);
        yield return ExperimentFactory.Make(ctx, "E17-APP", "Görünür rüzgâr hızı",
            PlantKind.LiveFamilyPhysics, CheckKind.PlantValidation, "Yelkin sailboat",
            "v_app = v_wind - v_boat",
            "Yelken modeli görünür rüzgârı bu farkla kurar.",
            "m/s",
            "Hesaplanan görünür hız analitik farka eşittir.",
            $"app={ErrorMath.Fmt(eval.ApparentWindSpeedMps)}; ref={ErrorMath.Fmt(appRef)}",
            appRef, eval.ApparentWindSpeedMps, 1e-12,
            "Vektör farkı 1e-12.",
            "Rüzgâr (0,-6), tekne (1.5,0).",
            ErrorMath.Compare(eval.ApparentWindSpeedMps, appRef, 1e-12, 1e-12),
            "SailboatDynamicsModel.ComputeWrench");

        var sailSource = RuntimeProbe.InspectSailRuntimeSource(ctx.HydronomRoot);
        var vehicle = new VehicleState(Vec3.Zero, Orientation.Zero, new Vec3(0.6, 0, 0), new Vec3(0, 0, 20), Vec3.Zero, Vec3.Zero);
        var runtimeState = sailSource.UsesFromVehicleState
            ? RigidBody6DofState.FromVehicleState(vehicle)
            : new RigidBody6DofState(vehicle.Position, vehicle.Orientation, vehicle.LinearVelocity, vehicle.AngularVelocity);
        var radState = RigidBody6DofState.FromVehicleState(vehicle);
        var wRuntime = model.ComputeWrench(runtimeState, new Vec3(0, -5, 0), 40, -30);
        var wRad = model.ComputeWrench(radState, new Vec3(0, -5, 0), 40, -30);
        yield return ExperimentFactory.Make(ctx, "E17-UNITS", "Yelken yaw sönümü birimi",
            PlantKind.LiveRuntimeSequence, CheckKind.KnownDefect, "Yelkin sailboat",
            "Sönüm -10 * omega_z (rad/s)",
            sailSource.Note + " ApplySailEnvironment örnek metodu olduğu için tam Runtime örneği kurulmadı; durum kurulumu ağaç kaynağından türetildi.",
            "N·m",
            "20 deg/s doğru çevrilirse sönüm FromVehicleState momenti ile aynıdır.",
            $"Tz_runtime_source={ErrorMath.Fmt(wRuntime.WrenchWorld.TorqueBodyNm.Z)}; Tz_rad={ErrorMath.Fmt(wRad.WrenchWorld.TorqueBodyNm.Z)}; {sailSource.Note}",
            wRad.WrenchWorld.TorqueBodyNm.Z, wRuntime.WrenchWorld.TorqueBodyNm.Z, 0.2,
            "Kaynak FromVehicleState kullanıyorsa momentler 0.2 N·m içinde çakışır ve test geçer.",
            "wz=20 deg/s.",
            ErrorMath.Compare(wRuntime.WrenchWorld.TorqueBodyNm.Z, wRad.WrenchWorld.TorqueBodyNm.Z, 0.2, 0.05),
            "source-derived ApplySailEnvironment state construction",
            "NA-001,HN-005");

        var heeled = ExperimentFactory.Rest(0, new Orientation(8, 0, 0));
        var after = RuntimeProbe.ApplyEnvironmentPostStep(heeled, surfaceWater: true, aerial: false);
        yield return ExperimentFactory.Make(ctx, "E17-HEEL", "Yelken yatmasının düzlem kelepçesi",
            PlantKind.LiveRuntimeSequence, CheckKind.PlantValidation, "Yelkin sailboat",
            "Denge yatması durumda kalmalıdır.",
            "Runtime ApplyEnvironmentAwareSyntheticPhysicsPostStep yansıma ile çağrıldı. Model EquilibriumHeelAngleDeg hesaplar.",
            "deg",
            "8 deg roll, yüzey post-step sonrası korunmalıdır.",
            $"roll_before=8; roll_after={ErrorMath.Fmt(after.Orientation.RollDeg)}; model heel={ErrorMath.Fmt(eval.EquilibriumHeelAngleDeg)}",
            8.0, after.Orientation.RollDeg, 0.01,
            "Üretim kelepçeyi kaldırırsa roll 8 deg kalır ve test geçer.",
            "Yüzey aracı Runtime post-step.",
            ErrorMath.Compare(after.Orientation.RollDeg, 8.0, 0.01, 0.01),
            "reflection: Program.ApplyEnvironmentAwareSyntheticPhysicsPostStep",
            "NEPTUNE-005,NEPTUNE-014");
    }

    private static IEnumerable<ExperimentRecord> GroundSlope(LabContext ctx)
    {
        double liveSlope = 10.0 * Math.PI / 180.0;
        var standing = new LivePlant(ctx, ctx.Arazi, ExperimentFactory.Rest(0, new Orientation(0, 10, 0)),
            new() { Ground = new GroundPlane(0, 0, 0, SlopeX: -Math.Tan(liveSlope), Friction: 0.55, RollingResistance: 0.045) }).Run(2, 0.05);
        double creep = standing.State.LinearVelocity.Length;
        yield return ExperimentFactory.Make(ctx, "E18-LIVE", "Zemin eğimi, canlı ARAZI",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "ARAZI UGV",
            "Eğimde F_parallel = m g sin(theta); tan(theta)<mu ise duruş.",
            "mu=0.55 varsayımdır. Komutsuz araç frenlidir. Kayma durumu E18-LIVE-SLIDE satırındadır.",
            "m/s",
            "10 deg ve mu=0.55 için araç durmalıdır; tutunma m g sin(theta) olmalıdır.",
            $"speed={ErrorMath.Fmt(creep)} m/s; moved={ErrorMath.Fmt(standing.State.Position.Length)} m; traction={ErrorMath.Fmt(standing.Last.TractionWorldN.Length)} N; m g sin={ErrorMath.Fmt(AnalyticReferences.SlopeParallelForceN(ctx.Arazi.MassKg, liveSlope))} N",
            0.0, creep, 0.15,
            "E18-LIB ile aynı 0.15 m/s sınırı.",
            "10 deg, mu=0.55, 2 s, dt=0.05.",
            ErrorMath.Compare(creep, 0, 0.15, 0) == Outcome.Pass ? ErrorMath.Compare(standing.Last.TractionWorldN.Length, AnalyticReferences.SlopeParallelForceN(ctx.Arazi.MassKg, liveSlope), 0, 0.02) : Outcome.Fail,
            "slope=10 deg; mu=0.55; T=2 s",
            "NEPTUNE-013,NEPTUNE-005");

        var arazi = ctx.Arazi;
        double slope = 10.0 * Math.PI / 180.0;
        var terrain = new SlopeTerrainHeightField(slope, 0.55, 0.045);
        var model = new GroundVehicleDynamicsModel(terrain);
        double z = terrain.Sample(0, 0).HeightM + 0.25 * Math.Cos(slope) - 0.01;
        var engine = PlantAdapters.CreateLibraryEngine(arazi, model, 0.01,
            new RigidBody6DofState(new Vec3(0, 0, z), Orientation.Zero, Vec3.Zero, Vec3.Zero));
        for (int i = 0; i < 200; i++)
            engine.StepStateOnly();
        double speed = engine.CurrentState.LinearVelocityWorldMps.Length;
        double fPar = AnalyticReferences.SlopeParallelForceN(arazi.MassKg, slope);
        bool hold = AnalyticReferences.HoldsOnSlope(slope, 0.55);
        yield return ExperimentFactory.Make(ctx, "E18-LIB", "Zemin eğimi, kütüphane GroundVehicleDynamicsModel",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "ARAZI UGV",
            "tan(theta)<mu ise statik tutuş kaymayı keser; aksi halde m g sin(theta) hızlandırır.",
            "mu=0.55 ve yay teması varsayılandır, ölçüm değildir. 2 s RK4, itki 0.",
            "m/s",
            "10 deg ve mu=0.55 için tan(theta)<mu; araç duruşa yakın kalmalıdır.",
            $"speed={ErrorMath.Fmt(speed)} m/s; x={ErrorMath.Fmt(engine.CurrentState.PositionWorldM.X)}; m g sin={ErrorMath.Fmt(fPar)} N; hold={hold}",
            0.0, speed, 0.15,
            "Yay teması oturması 0.15 m/s artık hıza izin verir. Canlı bitkide bu model yoktur.",
            "10 deg, mu=0.55, 2 s, dt=0.01.",
            hold && speed <= 0.15 ? Outcome.Pass : Outcome.Fail,
            "slope=10 deg; mu=0.55; T=2 s");
    }

    private static IEnumerable<ExperimentRecord> TireSlip(LabContext ctx)
    {
        var fy = GroundTirePhysics.ApplyLateralGripAndSlip(Vec3.Zero, new Vec3(1.0, 0.8, 0), 0.0);
        double expected = -Math.Clamp(0.8 * GroundTirePhysics.NominalLateralCorneringStiffnessNPerMps, -GroundTirePhysics.MaxLateralTireForceN, GroundTirePhysics.MaxLateralTireForceN);
        yield return ExperimentFactory.Make(ctx, "E19-LIVE", "Lastik yanal kayma, uygulama tutarlılığı",
            PlantKind.LiveFamilyPhysics, CheckKind.PlantValidation, "ARAZI UGV",
            "Uygulama tutarlılığı: F_y = -clamp(v_y * 55, 120 N)",
            "Bu satır GroundTirePhysics formülünü yeniden yazar; fiziksel kabul değildir. 55 N/(m/s) ölçüm değildir.",
            "N",
            "Yardımcı fonksiyon kendi belgelenmiş yasasını uygular.",
            $"Fy={ErrorMath.Fmt(fy.Y)}; formula={ErrorMath.Fmt(expected)}",
            expected, fy.Y, 1e-12,
            "Uygulama tutarlılığı 1e-12 N. Fiziksel lastik kabulü E19-LIB satırındadır.",
            "vy=0.8 m/s, slip=0.",
            ErrorMath.Compare(fy.Y, expected, 1e-12, 1e-12),
            "implementation consistency: GroundTirePhysics.ApplyLateralGripAndSlip",
            "NEPTUNE-013");

        var sat = GroundTirePhysics.ApplyLateralGripAndSlip(Vec3.Zero, new Vec3(2.0, 5.0, 0), 0.0);
        yield return ExperimentFactory.Make(ctx, "E19-SAT", "Lastik yanal doyum, uygulama tutarlılığı",
            PlantKind.LiveFamilyPhysics, CheckKind.PlantValidation, "ARAZI UGV",
            "Uygulama tutarlılığı: |F_y| <= 120 N",
            "Doyum sınırı GroundTirePhysics sabitidir, ölçüm değildir.",
            "N",
            "Yüksek kaymada yardımcı fonksiyon 120 N tavanını uygular.",
            $"Fy={ErrorMath.Fmt(sat.Y)}",
            -120.0, sat.Y, 1e-12,
            "Uygulama tutarlılığı. Fiziksel sürtünme konisi E19-LIB'dedir.",
            "vy=5 m/s.",
            ErrorMath.Compare(sat.Y, -120.0, 1e-12, 1e-12),
            "implementation consistency: saturation");

        var arazi = ctx.Arazi;
        var flat = new FlatTerrainHeightField(0.0, 0.55, 0.045);
        var ground = new GroundVehicleDynamicsModel(flat);
        double zContact = 0.25 - 0.01;
        var gState = new RigidBody6DofState(new Vec3(0, 0, zContact), Orientation.Zero, new Vec3(0.4, 0.6, 0), Vec3.Zero);
        var gWrench = ground.ComputeWrench(new DynamicsEvaluationContext(
            gState, PlantAdapters.LibraryParameters(arazi), null, Wrench6Dof.Zero, 0, 0));
        double nForce = gWrench.ForceWorldN.Z + arazi.MassKg * AnalyticReferences.StandardGravityMps2;
        double fTan = Math.Sqrt(gWrench.ForceWorldN.X * gWrench.ForceWorldN.X + gWrench.ForceWorldN.Y * gWrench.ForceWorldN.Y);
        double muN = 0.55 * Math.Max(nForce, 0.0);
        double slipPower = gWrench.ForceWorldN.Y * gState.LinearVelocityWorldMps.Y;
        bool cone = nForce > 1.0 && fTan <= muN + 1.0;
        bool oppose = gWrench.ForceWorldN.Y * gState.LinearVelocityWorldMps.Y < 0.0;
        bool dissipate = slipPower < 0.0;
        yield return ExperimentFactory.Make(ctx, "E19-LIB", "Lastik sürtünme konisi, kütüphane GroundVehicleDynamicsModel",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "ARAZI UGV",
            "|F_tangent| <= mu N; yanal kuvvet kaymaya karşı; F·v_slip <= 0.",
            "mu=0.55 ve düz CompactedDirt benzeri zemin varsayımdır. Normal kuvvet net Fz + mg ile kestirilir.",
            "N, W",
            "Temas varken teğetsel kuvvet koni içinde kalır, kaymaya karşıdır ve enerji yutar.",
            $"N={ErrorMath.Fmt(nForce)} N; |Ftan|={ErrorMath.Fmt(fTan)} N; muN={ErrorMath.Fmt(muN)} N; Fy={ErrorMath.Fmt(gWrench.ForceWorldN.Y)} N; Fy*vy={ErrorMath.Fmt(slipPower)} W",
            muN, fTan, 1.0,
            "Koni aşımı 1 N içinde tutulur. Ölçülen |Ftan| beklenen mu N tavanının altında olmalıdır; eşitlik beklenmez.",
            "düz zemin, vy=0.6 m/s, vx=0.4 m/s.",
            cone && oppose && dissipate && fTan <= muN + 0.25 ? Outcome.Pass : Outcome.Fail,
            "GroundVehicleDynamicsModel flat contact");

        // Half of the grip is asked for on level ground; the closed form of the steady tread gives the slip that this needs.
        const double mu = 0.55, asked = 0.5;
        double weight = arazi.MassKg * AnalyticReferences.StandardGravityMps2;
        var driven = new LivePlant(ctx, arazi, ExperimentFactory.Rest(vel: new Vec3(1, 0, 0)), new() { Ground = new GroundPlane(0, 0, 0, Friction: mu) });
        driven.Run(0.5, 0.05, new Vec3(asked * mu * weight, 0, 0));
        double kappa = 0, reference = 0, along = driven.State.LinearVelocity.X;
        for (int w = 0; w < 4; w++) kappa += (driven.WheelSpeedMps(w) - along) / Math.Max(Math.Abs(along), 0.05) / 4;
        double pull = driven.Last.TractionWorldN.X, pace = kappa * along;
        double share = pull / (mu * (0.8 + 0.2 * Math.Exp(-pace)) * weight);
        const double half = 0.05;
        reference = share * half / (1 - share * (1 + half));
        double reported = driven.Last.SlipRatio!.Average();
        yield return ExperimentFactory.Make(ctx, "E19-SLIPRATIO", "Boyuna kayma oranı",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "ARAZI UGV",
            "kappa = (omega r - v) / max(|v|, eps); durağan diş: F/(mu N) = kappa / (kappa + (1 + kappa) h)",
            "h=0.05 ve kayan pay 0.8 varsayımdır, lastik ölçümü değildir.",
            "1",
            "Çeken tekerlek zeminden hızlı döner; kayma çekiş kuvvetinin istediği kadardır.",
            $"kappa={ErrorMath.Fmt(kappa)}; reported={ErrorMath.Fmt(reported)}; reference={ErrorMath.Fmt(reference)}; traction={ErrorMath.Fmt(pull)} N; v={ErrorMath.Fmt(along)} m/s",
            reference, kappa, 0.005,
            "Hızlanan araçta diş sehimi tam durağan değildir; 0.005 kayma payı.",
            "Düz zemin, mu=0.55, çekiş mu N'in yarısı, 0.5 s.",
            Math.Abs(kappa - reported) < 1e-4 ? ErrorMath.Compare(kappa, reference, 0.005, 0.05) : Outcome.Fail,
            "VehiclePlant wheels",
            "NEPTUNE-013");
    }

    private static IEnumerable<ExperimentRecord> FamilyCoverage(LabContext ctx)
    {
        const double F = 10.0, T = 0.5, dt = 0.02;
        foreach (var profile in ctx.Profiles)
        {
            double vRef = AnalyticReferences.ConstantForceVelocity(F, profile.MassKg, T);
            var state = ExperimentFactory.Rest(profile.Medium == "Underwater" ? -1.0 : 0.0);
            int n = (int)Math.Round(T / dt);
            for (int i = 0; i < n; i++)
                state = PlantAdapters.IntegrateMarine(state, profile, new Vec3(F, 0, 0), Vec3.Zero, dt, zeroDrag: true, maxSpeed: 50);
            yield return ExperimentFactory.Make(ctx, "E01-" + profile.Folder, "Aile sabit kuvvet hızı",
                PlantKind.LiveCoreIntegrator, CheckKind.PlantValidation, profile.Family,
                "v = F t / m",
                "Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.",
                "m/s",
                "Her profil kendi kütlesiyle analitik hıza oturur.",
                $"vx={ErrorMath.Fmt(state.LinearVelocity.X)} m/s; m={profile.MassKg} kg",
                vRef, state.LinearVelocity.X, 1e-9,
                "Sıfır sürüklemede yarı-örtük Euler hızı tamdır.",
                "dt=0.02 s, T=0.5 s.",
                ErrorMath.Compare(state.LinearVelocity.X, vRef, 1e-9, 1e-9),
                $"profile={profile.Folder}; F={F}; T={T}");
        }
    }

    private static IEnumerable<ExperimentRecord> RotorThrust(LabContext ctx)
    {
        var quad = ctx.Quad;
        double T = AnalyticReferences.HoverThrustN(quad.MassKg);
        var live = new LivePlant(ctx, quad, ExperimentFactory.Rest(2.0), new() { Ground = new GroundPlane(0, 0, 0) }).Run(2, 0.02, new Vec3(0, 0, T)).State;
        yield return ExperimentFactory.Make(ctx, "E20-LIVE", "Rotor itki dengesi, canlı Quad",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Quad UAV",
            "T = m g iken az = 0",
            "Canlı gövde (VehiclePlant). Sürükleme hız 0 iken 0.",
            "m, m/s",
            "Hover'da irtifa ve dikey hız korunur. Zemin kelepçesi z>=0.",
            $"z={ErrorMath.Fmt(live.Position.Z)}; vz={ErrorMath.Fmt(live.LinearVelocity.Z)}; T={ErrorMath.Fmt(T)} N",
            2.0, live.Position.Z, 0.02,
            "2 s hover'da 2 cm sapma sayısal/kelepçe payıdır.",
            "z0=2 m, dt=0.02, 2 s.",
            ErrorMath.Compare(live.Position.Z, 2.0, 0.02, 0.01) == Outcome.Pass && Math.Abs(live.LinearVelocity.Z) < 0.02
                ? Outcome.Pass : Outcome.Fail,
            $"T=mg={T}; m={quad.MassKg}");

        var model = new AerialMultirotorDynamicsModel();
        double per = T / 4.0;
        Span<double> thrusts = stackalloc double[] { per, per, per, per };
        var wrench = model.ComputeWrenchFromRotorThrusts(thrusts, Orientation.Zero);
        yield return ExperimentFactory.Make(ctx, "E20-LIB", "Rotor itki dengesi, kütüphane multirotor",
            PlantKind.SimulationLibrary, CheckKind.PlantValidation, "Quad UAV",
            "Toplam rotor itkisi m g",
            "Varsayılan Quad-X; MaxThrustPerRotor 18 N.",
            "N",
            "Dört eşit rotor hover itkisi üretir; net yaw ~0.",
            $"Fz={ErrorMath.Fmt(wrench.ForceWorldN.Z)}; Tz={ErrorMath.Fmt(wrench.TorqueBodyNm.Z)}",
            T, wrench.ForceWorldN.Z, 1e-9,
            "Eşit dağıtım cebirseldir.",
            "Seviye hover.",
            ErrorMath.Compare(wrench.ForceWorldN.Z, T, 1e-6, 1e-6),
            "ComputeWrenchFromRotorThrusts");

        var dem = ctx.Demirag;
        double Td = AnalyticReferences.HoverThrustN(dem.MassKg);
        var liveD = new LivePlant(ctx, dem, ExperimentFactory.Rest(3.0), new() { Ground = new GroundPlane(0, 0, 0) }).Run(1, 0.02, new Vec3(0, 0, Td)).State;
        yield return ExperimentFactory.Make(ctx, "E20-LIVE-VTOL", "Rotor itki dengesi, canlı Demirag",
            PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, "Demirag VTOL",
            "T = m g",
            "Canlı Demirag VtolAerialDynamicsModel çağırmaz; AerialFlightPhysics kullanır.",
            "m",
            "Hover irtifası korunur. Geçiş/kanat canlıda yoktur.",
            $"z={ErrorMath.Fmt(liveD.Position.Z)}; vz={ErrorMath.Fmt(liveD.LinearVelocity.Z)}",
            3.0, liveD.Position.Z, 0.03,
            "1 s hover 3 cm.",
            "z0=3 m.",
            ErrorMath.Compare(liveD.Position.Z, 3.0, 0.03, 0.01),
            $"m={dem.MassKg}; T={Td}",
            "NEPTUNE-001,NEPTUNE-009");
    }

    private static double RotationalKe(VehicleState state, Vec3 inertia)
    {
        var w = state.AngularVelocity * (Math.PI / 180.0);
        return 0.5 * (inertia.X * w.X * w.X + inertia.Y * w.Y * w.Y + inertia.Z * w.Z * w.Z);
    }

    private static VtolAeroSpecification BuildDemiragSpec()
        => new(
            MassKg: 8.5,
            WingAreaM2: 0.62,
            WingspanM: 2.40,
            AirDensityKgM3: 1.225,
            ZeroLiftCl: 0.32,
            ClAlphaPerRad: 4.8,
            MaxCl: 1.35,
            ParasiticCd0: 0.038,
            OswaldEfficiency: 0.80,
            StallAirspeedMps: 11.5,
            TransitionStartAirspeedMps: 8.0,
            CruiseMinAirspeedMps: 14.5,
            MaxLiftRotorThrustN: 152.0,
            MaxPusherThrustN: 42.0,
            HasFixedWingSurfaces: true,
            HasForwardPusher: true,
            HasTransitionAeroData: true,
            AeroDataSource: "wind_tunnel_bench_v1");

    private static SailboatPhysicalSpec BuildYelkinSpec(LabProfile yelkin)
        => new(
            MassKg: yelkin.MassKg,
            SailAreaM2: 1.65,
            KeelAreaM2: 0.24,
            RudderAreaM2: 0.065,
            RudderLeverArmM: 1.12,
            MetacentricHeightM: 0.34,
            NoGoHalfAngleDeg: 40.0,
            AirDensityKgM3: 1.225,
            WaterDensityKgM3: 1025.0,
            HullSurgeDragLinear: yelkin.LinearDrag.X,
            HullSurgeDragQuad: yelkin.QuadraticDrag.X,
            HullSwayDragQuad: yelkin.QuadraticDrag.Y,
            HasAuxiliaryMotor: false);
}
