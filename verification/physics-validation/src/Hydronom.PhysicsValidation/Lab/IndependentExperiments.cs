using Hydronom.Core.Domain;

namespace Hydronom.PhysicsValidation;

/// <summary>
/// Checks of the live body whose expected values use nothing of the production code but numbers from the data sheet: areas and moments are integrated here, forces are
/// written out here, and energy and momentum are counted from the path that the body took instead of from its own report.
/// </summary>
public static class IndependentExperiments
{
    private const double G = 9.80665;

    /// <summary>Two side hulls of a twin hull, cut into strips: area of the waterplane and its second moment about the long axis.</summary>
    private static (double Area, double Moment) Waterplane(double length, double width, double share, int strips = 200_000)
    {
        // The hulls are as wide as the share says and lie at the outside.
        double area = 0, moment = 0, gap = width / 2 * (1 - share), dy = width / strips;
        for (int i = 0; i < strips; i++)
        {
            double y = -width / 2 + (i + 0.5) * dy;
            if (Math.Abs(y) < gap) continue;
            area += length * dy;
            moment += y * y * length * dy;
        }
        return (area, moment);
    }

    /// <summary>Path of a body in still water under constant forces, with its own small steps.</summary>
    private static double Depth(double z0, double seconds, double mass, double net, double c1, double c2) => z0 + AnalyticReferences.IntegrateVerticalDisplacement(seconds, mass, net, c1, c2);

    public static IEnumerable<ExperimentRecord> RunAll(LabContext ctx)
    {
        var (derun, mavera) = (ctx.Derun, ctx.Mavera);
        double rho = derun.FluidDensityKgM3, volume = derun.DisplacedVolumeM3, mass = derun.MassKg, k1 = derun.LiveLinearDrag.Z, k2 = derun.LiveQuadraticDrag.Z;
        LivePlant Diver(double extraKg, double extraM3, double z0 = -20) =>
            new(ctx, derun, ExperimentFactory.Rest(z0), change: m => m with { MassKg = mass + extraKg, Hull = m.Hull! with { DisplacedVolumeM3 = volume + extraM3 } });

        yield return Row(ctx, "I01-GM", "Doğrultma momenti, su hattı şeritlerinden", mavera, () =>
        {
            var body = new LivePlant(ctx, mavera, ExperimentFactory.Rest(0, new Orientation(5, 0, 0)));
            var (m, h) = (body.Model, body.Model.Hull!);
            var (area, moment) = Waterplane(h.LengthM, h.WidthM, h.WaterplaneCoefficient);
            double draft = m.MassKg / (h.FluidDensityKgM3 * area), under = m.MassKg / h.FluidDensityKgM3;
            double gm = draft / 2 + moment / under - (draft + m.CenterOfMassM.Z);
            const double first = 0.0002;
            double omega = body.Run(first, first).State.AngularVelocity.X * Math.PI / 180;
            return (-m.MassKg * G * gm * Math.Sin(5 * Math.PI / 180), m.InertiaKgM2.X * omega / first, 0, 0.02, "tau = -m g (KB + I/V - KG) sin(phi)", "N·m", "I ve A_wp bu dosyada sayısal toplanır; %2 ilk adımdaki sönüm payıdır.");
        });
        yield return Row(ctx, "I02-DRAFT", "Su çekimi, su hattı şeritlerinden", mavera, () =>
        {
            const double load = 5;
            var body = new LivePlant(ctx, mavera, ExperimentFactory.Rest(), new PlantSurroundings { ExternalForceWorldN = new Vec3(0, 0, -load * G) });
            var h = body.Model.Hull!;
            return (-load / (h.FluidDensityKgM3 * Waterplane(h.LengthM, h.WidthM, h.WaterplaneCoefficient).Area), body.Run(20, 0.05).State.Position.Z, 1e-4, 0.001, "dT = dm / (rho A_wp)", "m", "E23-LIVE-DRAFT alanı üretim kodundan alır; burada alan şeritlerden toplanır.");
        });
        yield return Row(ctx, "I03-BALLAST", "Sabit hacimde balast", derun, () =>
            (Depth(-20, 4, mass + 1, (rho * volume - mass - 1) * G, k1, k2), Diver(1, 0).Run(4, 0.02).State.Position.Z, 0.005, 0, "m' = m + 1 kg, V' = V: suda ağırlık 1 kg·g artar", "m", "Balast gövdenin içindedir, hacim büyümez. 4 s için 5 mm."));
        yield return Row(ctx, "I04-CARRIED-WATER", "Gövdeyle taşınan su", derun, () =>
            (Depth(-20, 4, mass + 1, (rho * volume - mass) * G, k1, k2), Diver(1, 1 / rho).Run(4, 0.02).State.Position.Z, 0.005, 0, "m' = m + 1 kg, V' = V + 1/rho: suda ağırlık değişmez, eylemsizlik artar", "m", "Aynı net kuvvet, daha çok kütle."));
        yield return Row(ctx, "I05-LOAD", "Kendi hacmi olan yük", derun, () =>
            (Depth(-20, 4, mass + 2.7, (rho * (volume + 0.001) - mass - 2.7) * G, k1, k2), Diver(2.7, 0.001).Run(4, 0.02).State.Position.Z, 0.005, 0, "Alüminyum blok: 2.7 kg, 1 litre; suda ağırlık (2.7 - rho/1000) g", "m", "Yük hem kütle hem hacim getirir."));
        yield return Row(ctx, "I06-VOLUME", "Kütle aynı, hacim büyür", derun, () =>
            (Depth(-20, 4, mass, (rho * (volume + 0.0005) - mass) * G, k1, k2), Diver(0, 0.0005).Run(4, 0.02).State.Position.Z, 0.005, 0, "V' = V + 0.5 l: yüzdürme rho dV g artar", "m", "Yüzdürücü köpük."));
        yield return Row(ctx, "I07-SHIPPED-BALLAST", "Profil çevirici balastta hacmi değiştirmez", derun, () =>
        {
            var profile = new Hydronom.Runtime.Vehicles.Loading.VehicleProfilePackageLoader().LoadProfile(Path.Combine(ctx.HydronomRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles", derun.Folder));
            var heavy = Hydronom.Core.Vehicles.Physics.VehiclePlantProfile.Model(profile, mass + 1, profile.Physical.Mass.InertiaKgM2, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero);
            return (volume, heavy.Hull!.DisplacedVolumeM3, 1e-12, 0, "V(m + dm) = V(m)", "m^3", "Önce hacim dm/rho kadar büyüyordu; balast temsil edilemiyordu.");
        });
        yield return Row(ctx, "I08-ENERGY-PATH", "Enerji hesabı, yalnız yoldan", derun, () =>
        {
            const double dt = 0.002;
            var push = new Vec3(18, 0, -3);
            var body = new LivePlant(ctx, derun, ExperimentFactory.Rest(-20));
            var drag1 = derun.LiveLinearDrag; var drag2 = derun.LiveQuadraticDrag;
            // Level and straight, so that body and world axes agree. Every force is written out here, the report of the plant is not read.
            double Power(Vec3 v) => push.X * v.X + push.Z * v.Z - (drag1.X + drag2.X * Math.Abs(v.X)) * v.X * v.X - (drag1.Z + drag2.Z * Math.Abs(v.Z)) * v.Z * v.Z;
            double sum = 0, last = 0;
            for (int i = 0; i < 5000; i++)
            {
                double now = Power(body.Run(dt, dt, push).State.LinearVelocity);
                sum += 0.5 * dt * (last + now);
                last = now;
            }
            var s = body.State;
            double v2 = s.LinearVelocity.X * s.LinearVelocity.X + s.LinearVelocity.Y * s.LinearVelocity.Y + s.LinearVelocity.Z * s.LinearVelocity.Z;
            return (sum, 0.5 * mass * v2 - (rho * volume - mass) * G * (s.Position.Z + 20), 0.02, 0.005, "∫(F - D(v))·v dt = dE_k + dE_p", "J", "İtki yalpa doğurmaz; güç bu dosyadaki kuvvetlerden, 2 ms yamuk kuralıyla.");
        });
        yield return Row(ctx, "I09-MOMENTUM", "İtme ve momentum, akıntıda Mavera", mavera, () =>
        {
            const double dt = 0.002, stream = 0.7;
            double c1 = mavera.LiveLinearDrag.X, c2 = mavera.LiveQuadraticDrag.X, impulse = 0, v = 0;
            var body = new LivePlant(ctx, mavera, ExperimentFactory.Rest(), new PlantSurroundings { FlowWorldMps = new Vec3(stream, 0, 0) });
            double F(double u) => 60 - (c1 + c2 * Math.Abs(u - stream)) * (u - stream);
            for (int i = 0; i < 5000; i++)
            {
                double before = v;
                v = body.Run(dt, dt, new Vec3(60, 0, 0)).State.LinearVelocity.X;
                impulse += 0.5 * dt * (F(before) + F(v));
            }
            return (impulse, body.Model.MassKg * v, 0, 0.005, "∫(F - D(v - U)) dt = m v", "N·s", "Kuvvetler bu dosyada yazılıdır; dalga ve temas yok.");
        });
        yield return Row(ctx, "I10-SURFACE", "Yüzeyde denge, kısmen batık Derun", derun, () =>
        {
            var body = new LivePlant(ctx, derun, ExperimentFactory.Rest(-0.6));
            double height = body.Model.Hull!.HeightM, share = mass / (rho * volume);
            return (height * (0.5 - share), body.Run(120, 0.05).State.Position.Z, 0.002, 0, "rho V s g = m g; z = H (1/2 - s)", "m", "Sınır koşulu: gövde yüzeyi keser. Batan pay yükseklikle doğrusaldır (kutu varsayımı).");
        });
        yield return Row(ctx, "I11-SENSITIVITY", "Uç hızın sürüklemeye duyarlılığı", derun, () =>
        {
            const double push = 18;
            double c1 = derun.LiveLinearDrag.X, c2 = derun.LiveQuadraticDrag.X;
            double End(double scale) => new LivePlant(ctx, derun, ExperimentFactory.Rest(-50), change: m => m with { QuadraticDragBody = new(c2 * scale, m.QuadraticDragBody.Y, m.QuadraticDragBody.Z), Hull = null })
                .Run(60, 0.05, new Vec3(push, 0, 0)).State.LinearVelocity.X;
            // From c1 v + c2 v^2 = F by implicit differentiation.
            double v = (-c1 + Math.Sqrt(c1 * c1 + 4 * c2 * push)) / (2 * c2);
            return (-c2 * v / (c1 + 2 * c2 * v), (Math.Log(End(1.01)) - Math.Log(End(0.99))) / (Math.Log(1.01) - Math.Log(0.99)), 0, 0.01, "dln v / dln c2 = -c2 v / (c1 + 2 c2 v)", "1", "Merkezî fark, ±%1.");
        });
        yield return Row(ctx, "I12-CONVERGENCE", "Yakınsama, bağlaşık hareket", derun, () =>
        {
            // All axes at once, with drag, weight, buoyancy and turning. The body cuts a long step into short ones by itself, so only steps that it leaves whole can show the order.
            LivePlant End(double dt) => new LivePlant(ctx, derun, ExperimentFactory.Rest(-20, vel: new Vec3(0.8, 0.2, 0)), change: m => m with { Gear = null }).Run(1.6, dt, new Vec3(12, 2, -1), new Vec3(0, 0.05, 0.1));
            var (exact, coarse, fine) = (End(0.0005).State.Position, End(0.005), End(0.0025));
            double order = coarse.Last.SubSteps == 1 && fine.Last.SubSteps == 1 ? AnalyticReferences.ObservedOrder((coarse.State.Position - exact).Length, (fine.State.Position - exact).Length) : double.NaN;
            return (4, order, 0.6, 0, "Hata dt^4 ile küçülür", "1", "5 ms ve 2.5 ms; referans 0.5 ms. Uzun adımı gövde kendisi böler (0.04 s içinde 7 parça); o yüzden canlı 50 ms adımda hata 1e-9 m altındadır.");
        });
    }

    private static ExperimentRecord Row(LabContext ctx, string id, string title, LabProfile profile, Func<(double Expected, double Measured, double Abs, double Rel, string Law, string Unit, string Why)> run)
    {
        var r = run();
        return ExperimentFactory.Make(ctx, id, title, PlantKind.LiveVehiclePlant, CheckKind.PlantValidation, profile.Family, r.Law, "Beklenen değer üretim kodunu çağırmaz; yalnız profil sayılarını kullanır.", r.Unit,
            "Canlı gövde bağımsız hesapla uyuşur.", $"measured={ErrorMath.Fmt(r.Measured)}; reference={ErrorMath.Fmt(r.Expected)}", r.Expected, r.Measured, Math.Max(r.Abs, r.Rel * Math.Abs(r.Expected)), r.Why, "Tek araç, üretim profili.",
            ErrorMath.Compare(r.Measured, r.Expected, r.Abs, r.Rel), $"profile={profile.Folder}; independent reference");
    }
}
