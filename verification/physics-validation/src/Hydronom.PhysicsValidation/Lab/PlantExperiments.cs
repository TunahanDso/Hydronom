using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.Vehicles.Loading;

namespace Hydronom.PhysicsValidation;

/// <summary>The body that the Runtime moves in its live step, made from the shipped profile by the same loader, resolver and mapper.</summary>
public sealed class LivePlant
{
    private readonly VehiclePlant _plant;
    public VehicleState State { get; private set; }
    public PlantSurroundings Around { get; set; }
    public PlantStepReport Last { get; private set; } = null!;
    public VehiclePlantModel Model => _plant.Model;
    public double WheelSpeedMps(int wheel) => _plant.WheelSpeedMps(wheel) ?? double.NaN;

    public LivePlant(LabContext ctx, LabProfile lab, VehicleState start, PlantSurroundings around = default, Func<VehiclePlantModel, VehiclePlantModel>? change = null)
    {
        VehicleProfile profile = new VehicleProfilePackageLoader().LoadProfile(Path.Combine(ctx.HydronomRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles", lab.Folder));
        var p = VehicleProfilePhysicsResolver.Resolve(profile);
        var model = VehiclePlantProfile.Model(profile, p.MassKg, p.Inertia, p.LinearDragBody, p.QuadraticDragBody, p.AngularLinearDragBody, p.AngularQuadraticDragBody);
        _plant = new(change?.Invoke(model) ?? model);
        (State, Around) = (start, around);
    }

    public LivePlant Run(double seconds, double dt, Vec3 forceBody = default, Vec3 torqueBody = default)
    {
        int n = (int)Math.Round(seconds / dt);
        for (int i = 0; i < n; i++)
        {
            State = _plant.Step(State, forceBody, torqueBody, dt, Around, out var report);
            Last = report;
        }
        return this;
    }
}

/// <summary>Laws that the live body must keep beyond the rows of the known defects. The references are closed forms or conservation, not the plant itself.</summary>
public static class PlantExperiments
{
    private const double G = 9.80665;

    public static IEnumerable<ExperimentRecord> RunAll(LabContext ctx)
    {
        yield return Row(ctx, "E21-LIVE-ENERGY", "Dönme enerjisi, canlı gövde", ctx.Derun, () =>
        {
            var inertia = new Vec3(1.2, 1.5, 1.8);
            var body = new LivePlant(ctx, ctx.Derun, ExperimentFactory.Rest(-50, omegaDeg: new Vec3(30, -10, 40)), change: m => m with
            {
                InertiaKgM2 = inertia, Hull = null, Gear = null, LinearDragBody = Vec3.Zero, QuadraticDragBody = Vec3.Zero, AngularLinearDragBody = Vec3.Zero, AngularQuadraticDragBody = Vec3.Zero
            });
            double before = SpinJ(body.State, inertia);
            return (before, SpinJ(body.Run(20, 0.05).State, inertia), 1e-4 * before, 0, "Torksuz rijit cisimde dönme enerjisi sabittir.", "J", "E10-LIVE ile aynı 1e-4 bağıl sınır; canlı adım dt=0.05 s.");
        });
        yield return Row(ctx, "E21-LIVE-ORDER", "Yakınsama mertebesi, canlı gövde", ctx.Derun, () =>
        {
            double Error(double dt)
            {
                var body = new LivePlant(ctx, ctx.Derun, ExperimentFactory.Rest(-50, vel: new Vec3(1, 0, 0)), change: m => m with { MassKg = 13.5, Hull = null, Gear = null, LinearDragBody = new Vec3(8, 8, 8), QuadraticDragBody = Vec3.Zero, AngularLinearDragBody = Vec3.Zero, AngularQuadraticDragBody = Vec3.Zero });
                return Math.Abs(body.Run(2, dt).State.LinearVelocity.X - Math.Exp(-8 * 2 / 13.5));
            }
            return (4, AnalyticReferences.ObservedOrder(Error(0.05), Error(0.025)), 0.4, 0, "v = v0 exp(-c t / m); RK4 hatası dt^4 ile küçülür.", "1", "E14-LIB ile aynı 0.4 mertebe payı.");
        });
        yield return Row(ctx, "E22-LIVE-BUDGET", "İş-enerji bilançosu, canlı Derun", ctx.Derun, () =>
        {
            var body = new LivePlant(ctx, ctx.Derun, ExperimentFactory.Rest(-6));
            double work = 0, loss = 0;
            for (int i = 0; i < 400; i++)
            {
                body.Run(0.05, 0.05, new Vec3(18, 0, -3), new Vec3(0, 0, i < 100 ? 0.4 : 0));
                work += body.Last.ActuatorWorkJ;
                loss += body.Last.DragLossJ;
            }
            var (s, m) = (body.State, body.Model);
            double net = AnalyticReferences.BuoyancyNetForceN(m.MassKg, m.Hull!.DisplacedVolumeM3, m.Hull.FluidDensityKgM3);
            double stored = 0.5 * m.MassKg * s.LinearVelocity.Length * s.LinearVelocity.Length + SpinJ(s, m.InertiaKgM2) - net * (s.Position.Z + 6);
            return (work - loss, stored, 0.02, 0.005, "İtki işi - sürükleme kaybı = kinetik + potansiyel enerji.", "J", "Adım içi iş ve kayıp RK4 ağırlıklarıyla toplanır; 20 s için binde 5.");
        });
        yield return Row(ctx, "E23-LIVE-ROLL", "Yalpa periyodu, canlı Mavera", ctx.Mavera, () =>
        {
            var body = new LivePlant(ctx, ctx.Mavera, ExperimentFactory.Rest(0, new Orientation(4, 0, 0)), change: m => m with { AngularLinearDragBody = Vec3.Zero, AngularQuadraticDragBody = Vec3.Zero });
            var m = body.Model;
            double gm = m.Hull!.RollGmM(m.MassKg, m.CenterOfMassM.Z), first = double.NaN, last = 0, before = 4, now = 0;
            int half = 0;
            for (int i = 1; i <= 4000 && half < 4; i++)
            {
                now = body.Run(0.002, 0.002).State.Orientation.RollDeg;
                if (Math.Sign(now) != Math.Sign(before) && now != 0)
                {
                    last = i * 0.002 - 0.002 * now / (now - before);
                    if (double.IsNaN(first)) first = last; else half++;
                }
                before = now;
            }
            double zeta = 0.15, expected = 2 * Math.PI * Math.Sqrt(m.InertiaKgM2.X / (m.MassKg * G * gm)) / Math.Sqrt(1 - zeta * zeta);
            return (expected, 2 * (last - first) / half, 0, 0.02, "T = 2 pi sqrt(I / (m g GM)) / sqrt(1 - zeta^2)", "s", "4 derece genlikte sin(phi) hatası binde birin altındadır; %2 periyot payı. zeta=0.15 kabuldür, ölçüm değildir.");
        });
        yield return Row(ctx, "E23-LIVE-DRAFT", "Yükle su çekimi, canlı Mavera", ctx.Mavera, () =>
        {
            const double load = 5;
            var body = new LivePlant(ctx, ctx.Mavera, ExperimentFactory.Rest(), new PlantSurroundings { ExternalForceWorldN = new Vec3(0, 0, -load * G) });
            var h = body.Model.Hull!;
            return (-load / (h.FluidDensityKgM3 * h.WaterplaneAreaM2), body.Run(20, 0.05).State.Position.Z, 1e-4, 0.001, "dT = dm / (rho A_wp)", "m", "Denge 20 s sonra 0.1 mm içinde olmalıdır. Su hattı katsayısı 0.55 kabuldür.");
        });
        yield return Row(ctx, "E18-LIVE-SLIDE", "Düşük tutunmalı eğimde kayma, canlı ARAZI", ctx.Arazi, () =>
        {
            double slope = 10 * Math.PI / 180, mu = 0.1;
            var body = new LivePlant(ctx, ctx.Arazi, ExperimentFactory.Rest(0, new Orientation(0, 10, 0)),
                new PlantSurroundings { Ground = new GroundPlane(0, 0, 0, SlopeX: -Math.Tan(slope), Friction: mu) }, m => m with { QuadraticDragBody = Vec3.Zero });
            double v1 = body.Run(5, 0.05).State.LinearVelocity.Length, v2 = body.Run(1, 0.05).State.LinearVelocity.Length;
            return (G * (Math.Sin(slope) - 0.8 * mu * Math.Cos(slope)), v2 - v1, 0, 0.02, "a = g (sin(theta) - mu_k cos(theta)), mu_k = 0.8 mu", "m/s^2", "tan(10°)=0.176 > 0.1 olduğundan araç kayar. mu_k/mu=0.8 kabuldür.");
        });
        yield return Row(ctx, "E24-LIVE-BRAKE", "Fren mesafesi, canlı ARAZI", ctx.Arazi, () =>
        {
            const double v0 = 3, mu = 0.6;
            var body = new LivePlant(ctx, ctx.Arazi, ExperimentFactory.Rest(vel: new Vec3(v0, 0, 0)), new PlantSurroundings { Ground = new GroundPlane(0, 0, 0, Friction: mu) }, m => m with { QuadraticDragBody = Vec3.Zero });
            body.Run(3, 0.05);
            // Locked wheels slide with a grip between 0.8 mu and mu: integrate v dv / (g mu(v)) for the reference.
            double way = 0;
            for (int i = 0; i < 100_000; i++) { double v = v0 * (i + 0.5) / 100_000; way += v * (v0 / 100_000) / (G * mu * (0.8 + 0.2 * Math.Exp(-v))); }
            return (way, body.State.Position.X, 0, 0.03, "d = integral v dv / (g mu(v)); alt sınır v0^2 / (2 mu g)", "m", "Tekerlek kilitlenmesi 20 ms sürer; %3 bunu ve yay salınımını kapsar.");
        });
        yield return Row(ctx, "E24-LIVE-CLIMB", "Tutunmayı aşan tırmanış isteği, canlı ARAZI", ctx.Arazi, () =>
        {
            double slope = 20 * Math.PI / 180, mu = 0.3;
            var body = new LivePlant(ctx, ctx.Arazi, ExperimentFactory.Rest(0, new Orientation(0, -20, 0)), new PlantSurroundings { Ground = new GroundPlane(0, 0, 0, SlopeX: Math.Tan(slope), Friction: mu) });
            body.Run(4, 0.05, new Vec3(200, 0, 0));
            double along = body.State.Position.X;
            return (-1, Math.Sign(Math.Min(0, along)), 0, 0, "tan(20°)=0.364 > mu=0.3: araç motor gücü ne olursa olsun çıkamaz.", "yön", "İşaret karşılaştırması; pay yoktur.");
        });
    }

    private static double SpinJ(VehicleState state, Vec3 inertia)
    {
        var w = state.AngularVelocity * (Math.PI / 180.0);
        return 0.5 * (inertia.X * w.X * w.X + inertia.Y * w.Y * w.Y + inertia.Z * w.Z * w.Z);
    }

    private static ExperimentRecord Row(LabContext ctx, string id, string title, LabProfile profile, Func<(double Expected, double Measured, double Abs, double Rel, string Law, string Unit, string Why)> run)
    {
        var r = run();
        return ExperimentFactory.Make(ctx, id, title, PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, profile.Family, r.Law, "Profil değerleri tasarım girdisidir, ölçüm değildir.", r.Unit,
            "Canlı gövde kapalı biçimle uyuşur.", $"measured={ErrorMath.Fmt(r.Measured)}; reference={ErrorMath.Fmt(r.Expected)}", r.Expected, r.Measured, Math.Max(r.Abs, r.Rel * Math.Abs(r.Expected)), r.Why, "Tek araç, üretim profili.",
            ErrorMath.Compare(r.Measured, r.Expected, r.Abs, r.Rel), $"profile={profile.Folder}; VehiclePlant");
    }
}
