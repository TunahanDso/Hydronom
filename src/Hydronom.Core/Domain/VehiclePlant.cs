using System;

namespace Hydronom.Core.Domain
{
    /// <summary>The medium that carries a simulated vehicle.</summary>
    public enum PlantMedium { Underwater, WaterSurface, Air, Ground }

    /// <summary>
    /// Shape of a hull as far as hydrostatics needs it. A floating hull displaces its own weight, so only its waterplane has to be known.
    /// </summary>
    /// <param name="DisplacedVolumeM3">Volume of a submerged body. A surface hull does not use it: Archimedes gives its volume from its mass.</param>
    /// <param name="WaterplaneCoefficient">Share of length times width that cuts the water. The rest is the gap between two side hulls; 1 is a barge.</param>
    /// <param name="TransverseGmM">Metacentric height when it is known from elsewhere. Null computes it from the waterplane.</param>
    public sealed record HullGeometry(double DisplacedVolumeM3, double FluidDensityKgM3, Vec3 CenterOfBuoyancyM, double LengthM, double WidthM, double HeightM,
        double WaterplaneCoefficient = HullGeometry.AssumedWaterplaneCoefficient, double? TransverseGmM = null)
    {
        /// <summary>Assumption for a small twin hull whose waterplane was never measured.</summary>
        public const double AssumedWaterplaneCoefficient = 0.55;
        public double WaterplaneAreaM2 => WaterplaneCoefficient * LengthM * WidthM;
        public double DraftM(double massKg) => massKg / (FluidDensityKgM3 * WaterplaneAreaM2);
        /// <summary>Second moments of the waterplane of two side hulls about the long and the cross axis.</summary>
        public double RollAreaMomentM4 => LengthM * Math.Pow(WidthM, 3) * (1 - Math.Pow(1 - WaterplaneCoefficient, 3)) / 12;
        public double PitchAreaMomentM4 => WaterplaneCoefficient * WidthM * Math.Pow(LengthM, 3) / 12;
        public double RollGmM(double massKg, double centerOfMassZ) => TransverseGmM ?? Gm(RollAreaMomentM4, massKg, centerOfMassZ);
        public double PitchGmM(double massKg, double centerOfMassZ) => Gm(PitchAreaMomentM4, massKg, centerOfMassZ);
        // GM = KB + BM - KG with the origin of the body in the waterline.
        private double Gm(double areaMoment, double massKg, double centerOfMassZ)
        {
            double draft = DraftM(massKg);
            return 0.5 * draft + areaMoment * FluidDensityKgM3 / massKg - (draft + centerOfMassZ);
        }
    }

    /// <summary>Four points on which a vehicle stands: wheels, skids or a keel.</summary>
    /// <param name="FootZ">Height of the points in the body frame when the vehicle rests.</param>
    /// <param name="WheelMassKg">Inertia of one wheel with its drive, referred to its rim. Null for feet that do not turn.</param>
    /// <param name="FreeSpeedMps">Rim speed at which the drive has no force left.</param>
    public sealed record ContactGear(double HalfBaseM, double HalfTrackM, double FootZ, double? WheelMassKg = null, double FreeSpeedMps = 0);

    /// <summary>What the simulation knows about the body of a vehicle.</summary>
    /// <param name="SpeedEnvelopeMps">Highest speed for which the profile was made. It limits nothing here; the step report says when it was left.</param>
    public sealed record VehiclePlantModel(PlantMedium Medium, double MassKg, Vec3 InertiaKgM2, Vec3 CenterOfMassM, Vec3 LinearDragBody, Vec3 QuadraticDragBody,
        Vec3 AngularLinearDragBody, Vec3 AngularQuadraticDragBody, HullGeometry? Hull = null, ContactGear? Gear = null, double SpeedEnvelopeMps = double.PositiveInfinity, double GravityMps2 = 9.80665)
    {
        public void Validate()
        {
            static bool Positive(double v) => double.IsFinite(v) && v > 0;
            static bool Finite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
            if (!Positive(MassKg)) throw new ArgumentOutOfRangeException(nameof(MassKg));
            if (!Positive(InertiaKgM2.X) || !Positive(InertiaKgM2.Y) || !Positive(InertiaKgM2.Z)) throw new ArgumentOutOfRangeException(nameof(InertiaKgM2));
            if (!Finite(CenterOfMassM) || !Finite(LinearDragBody) || !Finite(QuadraticDragBody) || !Finite(AngularLinearDragBody) || !Finite(AngularQuadraticDragBody))
                throw new ArgumentException("Drag and center of mass must be finite.");
            if (Hull is { } h && (!Positive(h.FluidDensityKgM3) || !Positive(h.LengthM) || !Positive(h.WidthM) || !Positive(h.HeightM) || !(h.WaterplaneCoefficient is > 0 and <= 1)))
                throw new ArgumentOutOfRangeException(nameof(Hull));
        }
    }

    /// <summary>The solid ground around a place: a plane through it, with what a tyre or a foot finds there.</summary>
    public readonly record struct GroundPlane(double X, double Y, double Z, double SlopeX = 0, double SlopeY = 0, double Friction = 0.6, double RollingResistance = 0.0)
    {
        public double At(double x, double y) => Z + SlopeX * (x - X) + SlopeY * (y - Y);
        public Vec3 Normal { get { double l = Math.Sqrt(1 + SlopeX * SlopeX + SlopeY * SlopeY); return new(-SlopeX / l, -SlopeY / l, 1 / l); } }
    }

    /// <summary>A deck that moves under the vehicle. It ends at its edges; a foot beyond them finds no support.</summary>
    /// <param name="ClampHoldN">Force with which closed clamps hold each foot against pulling off. Zero while they are open.</param>
    public readonly record struct MovingDeck(Vec3 CenterM, Orientation Orientation, Vec3 VelocityWorldMps, Vec3 AngularVelocityWorldRad, double HalfLengthM, double HalfWidthM, double Friction = 0.6, double ClampHoldN = 0);

    /// <summary>What surrounds the vehicle during one step. The host of the simulated world fills it; no decision reads it.</summary>
    public readonly record struct PlantSurroundings
    {
        /// <summary>Velocity of the water around a hull, or of the air around an aircraft and a ground vehicle.</summary>
        public Vec3 FlowWorldMps { get; init; }
        public double SurfaceZ { get; init; }
        /// <summary>Slope of the water surface under the hull and the speed at which it rises: the waves that the hull is long enough to follow.</summary>
        public double SurfaceSlopeX { get; init; }
        public double SurfaceSlopeY { get; init; }
        public double SurfaceRateMps { get; init; }
        public GroundPlane? Ground { get; init; }
        public MovingDeck? Deck { get; init; }
        public Vec3 ExternalForceWorldN { get; init; }
        public Vec3 ExternalTorqueBodyNm { get; init; }
    }

    /// <summary>Everything that acted during one step, averaged over it. The net force is exactly what changed the momentum.</summary>
    public sealed record PlantStepReport(double Dt, int SubSteps, Vec3 ActuatorForceWorldN, Vec3 ExternalForceWorldN, Vec3 GravityWorldN, Vec3 BuoyancyWorldN, Vec3 DragWorldN,
        Vec3 GroundReactionWorldN, Vec3 TractionWorldN, Vec3 NetForceWorldN, Vec3 ActuatorTorqueBodyNm, Vec3 RestoringTorqueBodyNm, Vec3 DampingTorqueBodyNm, Vec3 NetTorqueBodyNm,
        Vec3 InitialForceWorldN, Vec3 InitialTorqueBodyNm, double DragLossJ, double SlidingLossJ, double RollingLossJ, double ActuatorWorkJ, double SubmergedShare,
        double[]? WheelSpeedMps, double[]? SlipRatio, int FeetOnGround, int FeetOnDeck, Vec3 ForceOnDeckWorldN, Vec3 TorqueOnDeckWorldNm, bool EnvelopeLeft);

    /// <summary>
    /// The simulated body of a vehicle in its medium. One law for all four media: weight, buoyancy, drag against the moving medium, righting moments of the hull,
    /// feet and wheels on sloping ground or on a moving deck, and the full rotation of a rigid body. Runge-Kutta of fourth order in steps that are short enough
    /// for the stiffest part. It keeps what lives between two steps: the speed of the wheels and the deflection of the tyres.
    /// </summary>
    /// <remarks>
    /// Assumptions that no measurement backs: damping of heave and roll by radiated waves (15 % of critical at least), spring travel of the feet, and the shape of
    /// the tyre curve. Added mass is left out; see docs/confluence/P12_RISK_REGISTER.md for what that means.
    /// </remarks>
    public sealed class VehiclePlant
    {
        private const double LeastDampingRatio = 0.15, RestCompressionM = 0.01, FootDampingRatio = 0.6;
        /// <summary>Slip at which a tyre gives half of its grip: deflection of the tread over the length of its contact.</summary>
        public const double HalfGripSlip = 0.05;
        private const double TreadM = 0.005, ContactLengthM = TreadM / HalfGripSlip, SlidingShare = 0.8, SlidingSpeedMps = 1.0;
        private const double RollingEpsMps = 0.03, SlipEpsMps = 0.05;
        private const int Feet = 4, Body = 13, PerFoot = 4, States = Body + Feet * PerFoot;

        private readonly VehiclePlantModel _m;
        // Rim speed and tread deflection (world frame) of each foot.
        private readonly double[] _feet = new double[Feet * PerFoot];
        private readonly double _draft, _heaveK, _heaveC, _rollK, _pitchK, _rollC, _pitchC, _footK, _footC, _treadC;

        public VehiclePlant(VehiclePlantModel model)
        {
            ArgumentNullException.ThrowIfNull(model);
            model.Validate();
            _m = model;
            double weight = model.MassKg * model.GravityMps2;
            if (model is { Medium: PlantMedium.WaterSurface, Hull: { } h })
            {
                _draft = h.DraftM(model.MassKg);
                _heaveK = h.FluidDensityKgM3 * model.GravityMps2 * h.WaterplaneAreaM2;
                (_rollK, _pitchK) = (weight * h.RollGmM(model.MassKg, model.CenterOfMassM.Z), weight * h.PitchGmM(model.MassKg, model.CenterOfMassM.Z));
                static double Damping(double known, double stiffness, double inertia) => Math.Max(known, 2 * LeastDampingRatio * Math.Sqrt(Math.Max(0, stiffness) * inertia));
                (_heaveC, _rollC, _pitchC) = (Damping(model.LinearDragBody.Z, _heaveK, model.MassKg), Damping(model.AngularLinearDragBody.X, _rollK, model.InertiaKgM2.X), Damping(model.AngularLinearDragBody.Y, _pitchK, model.InertiaKgM2.Y));
            }
            _footK = weight / RestCompressionM / Feet;
            _footC = 2 * FootDampingRatio * Math.Sqrt(_footK * model.MassKg / Feet);
            _treadC = 0.5 * Math.Sqrt(0.5 * weight / Feet / TreadM * model.MassKg / Feet);
        }

        public VehiclePlantModel Model => _m;
        /// <summary>Rim speed of a wheel, as its encoder turns with it. Null for a vehicle without wheels.</summary>
        public double? WheelSpeedMps(int wheel) => _m.Gear?.WheelMassKg is null ? null : _feet[wheel * PerFoot];

        /// <summary>Slip of a driven wheel: how much faster its rim turns than the ground passes.</summary>
        public static double SlipRatio(double rimSpeedMps, double groundSpeedMps) => (rimSpeedMps - groundSpeedMps) / Math.Max(Math.Abs(groundSpeedMps), SlipEpsMps);

        /// <summary>Share of the available grip that a steadily rolling tyre passes on at a slip ratio.</summary>
        public static double GripShare(double slipRatio)
        {
            double s = Math.Abs(slipRatio), rolling = Math.Abs(1 + slipRatio);
            return Math.Sign(slipRatio) * s / (s + rolling * HalfGripSlip);
        }

        /// <summary>Resistance of a medium that moves itself. A vehicle that drifts with it feels none.</summary>
        public static Vec3 DragBody(Orientation orientation, Vec3 velocityWorld, Vec3 flowWorld, Vec3 linear, Vec3 quadratic) =>
            Resist(orientation.WorldToBody(velocityWorld - flowWorld), linear, quadratic);

        private static Vec3 Resist(Vec3 v, Vec3 c1, Vec3 c2) => new(-(c1.X + c2.X * Math.Abs(v.X)) * v.X, -(c1.Y + c2.Y * Math.Abs(v.Y)) * v.Y, -(c1.Z + c2.Z * Math.Abs(v.Z)) * v.Z);

        private struct Sums
        {
            public Vec3 Drag, Gravity, Buoyancy, Normal, Traction, Net, Restoring, Damping, NetTorque, OnDeck, DeckTorque, FirstForce, FirstTorque, Actuator, External;
            public double DragW, SlideW, RollW, WorkW, Share;
            public int Ground, Deck;
        }

        public VehicleState Step(in VehicleState start, Vec3 forceBody, Vec3 torqueBody, double dt, in PlantSurroundings around, out PlantStepReport report)
        {
            if (!(dt > 0) || !double.IsFinite(dt)) throw new ArgumentOutOfRangeException(nameof(dt));
            const double rad = Math.PI / 180;
            Span<double> y = stackalloc double[States], k1 = stackalloc double[States], k2 = stackalloc double[States], k3 = stackalloc double[States], k4 = stackalloc double[States], t = stackalloc double[States];
            var o = start.Orientation.Sanitized();
            (y[0], y[1], y[2]) = (start.Position.X, start.Position.Y, start.Position.Z);
            (y[3], y[4], y[5], y[6]) = (o.Qw, o.Qx, o.Qy, o.Qz);
            (y[7], y[8], y[9]) = (start.LinearVelocity.X, start.LinearVelocity.Y, start.LinearVelocity.Z);
            (y[10], y[11], y[12]) = (start.AngularVelocity.X * rad, start.AngularVelocity.Y * rad, start.AngularVelocity.Z * rad);
            _feet.CopyTo(y[Body..]);
            for (int i = 0; i < Body; i++) if (!double.IsFinite(y[i])) throw new InvalidOperationException("Invalid state for the vehicle plant.");
            int n = SubSteps(y, forceBody, torqueBody, dt, around);
            double h = dt / n;
            var sums = new Sums();
            for (int s = 0; s < n; s++)
            {
                double at = s * h;
                Rates(y, k1, forceBody, torqueBody, at, around, 1.0 / 6, ref sums, s == 0);
                Add(y, k1, h / 2, t); Rates(t, k2, forceBody, torqueBody, at + h / 2, around, 2.0 / 6, ref sums, false);
                Add(y, k2, h / 2, t); Rates(t, k3, forceBody, torqueBody, at + h / 2, around, 2.0 / 6, ref sums, false);
                Add(y, k3, h, t); Rates(t, k4, forceBody, torqueBody, at + h, around, 1.0 / 6, ref sums, false);
                for (int i = 0; i < States; i++) y[i] += h / 6 * (k1[i] + 2 * k2[i] + 2 * k3[i] + k4[i]);
                double q = Math.Sqrt(y[3] * y[3] + y[4] * y[4] + y[5] * y[5] + y[6] * y[6]);
                if (!(q > 0) || !double.IsFinite(q) || !double.IsFinite(y[7] + y[8] + y[9])) throw new InvalidOperationException("The vehicle plant diverged.");
                for (int i = 3; i < 7; i++) y[i] /= q;
            }
            y[Body..].CopyTo(_feet);
            var velocity = new Vec3(y[7], y[8], y[9]);
            double w = 1.0 / n;
            double[]? speeds = null, slips = null;
            if (_m.Gear?.WheelMassKg is not null)
            {
                (speeds, slips) = (new double[Feet], new double[Feet]);
                Rotate(y, new(1, 0, 0), out var ahead);
                double along = Vec3.Dot(velocity, ahead);
                for (int f = 0; f < Feet; f++) (speeds[f], slips[f]) = (_feet[f * PerFoot], SlipRatio(_feet[f * PerFoot], along));
            }
            report = new(dt, n, sums.Actuator * w, sums.External * w, sums.Gravity * w, sums.Buoyancy * w, sums.Drag * w, sums.Normal * w, sums.Traction * w, sums.Net * w, torqueBody, sums.Restoring * w,
                sums.Damping * w, sums.NetTorque * w, sums.FirstForce, sums.FirstTorque, sums.DragW * h, sums.SlideW * h, sums.RollW * h, sums.WorkW * h, sums.Share * w, speeds, slips, sums.Ground, sums.Deck,
                sums.OnDeck * w, sums.DeckTorque * w, velocity.Length > _m.SpeedEnvelopeMps + 1e-9);
            return start with
            {
                Position = new(y[0], y[1], y[2]), Orientation = new Orientation(y[3], y[4], y[5], y[6], fromQuaternion: true), LinearVelocity = velocity,
                AngularVelocity = new(y[10] / rad, y[11] / rad, y[12] / rad)
            };
        }

        private static void Add(ReadOnlySpan<double> y, ReadOnlySpan<double> k, double h, Span<double> t) { for (int i = 0; i < States; i++) t[i] = y[i] + h * k[i]; }

        /// <summary>Short enough for a fifth of the fastest time constant, and for the springs while something touches.</summary>
        private int SubSteps(ReadOnlySpan<double> y, Vec3 force, Vec3 torque, double dt, in PlantSurroundings around)
        {
            var v = new Vec3(y[7], y[8], y[9]) - around.FlowWorldMps;
            double speed = v.Length + force.Length / _m.MassKg * dt, spin = Math.Sqrt(y[10] * y[10] + y[11] * y[11] + y[12] * y[12]) + Math.Abs(torque.X / _m.InertiaKgM2.X) * dt + Math.Abs(torque.Y / _m.InertiaKgM2.Y) * dt + Math.Abs(torque.Z / _m.InertiaKgM2.Z) * dt;
            static double Max(Vec3 a) => Math.Max(Math.Abs(a.X), Math.Max(Math.Abs(a.Y), Math.Abs(a.Z)));
            double least = Math.Min(_m.InertiaKgM2.X, Math.Min(_m.InertiaKgM2.Y, _m.InertiaKgM2.Z));
            double drag = (Max(_m.LinearDragBody) + 2 * Max(_m.QuadraticDragBody) * speed) / _m.MassKg;
            double turn = (Math.Max(Max(_m.AngularLinearDragBody), Math.Max(_rollC, _pitchC)) + 2 * Max(_m.AngularQuadraticDragBody) * Math.Min(spin, 20)) / least;
            double swing = Math.Sqrt(Math.Max(_heaveK / _m.MassKg, Math.Max(Math.Max(0, _rollK) / _m.InertiaKgM2.X, Math.Max(0, _pitchK) / _m.InertiaKgM2.Y)));
            if (_m is { Medium: PlantMedium.Underwater, Hull: { } h })
                swing = Math.Max(swing, Math.Sqrt(h.FluidDensityKgM3 * h.DisplacedVolumeM3 * _m.GravityMps2 * Math.Max((h.CenterOfBuoyancyM - _m.CenterOfMassM).Length / least, 1 / (h.HeightM * _m.MassKg))));
            double rate = Math.Max(Math.Max(drag, turn), Math.Max(swing, spin));
            double step = Math.Min(0.05, rate > 0 ? 0.2 / rate : 0.05);
            if (NearContact(y, around, dt)) step = Math.Min(step, 0.00125);
            int n = (int)Math.Ceiling(dt / step - 1e-9);
            return n <= 4000 ? Math.Max(1, n) : throw new InvalidOperationException($"The vehicle plant is too stiff: {n} steps for {dt} s.");
        }

        private bool NearContact(ReadOnlySpan<double> y, in PlantSurroundings around, double dt)
        {
            if (_m.Gear is not { } g) return false;
            double reach = Math.Sqrt(g.HalfBaseM * g.HalfBaseM + g.HalfTrackM * g.HalfTrackM), low = y[2] + g.FootZ - reach - 0.05 + Math.Min(0, y[9]) * dt - 0.5 * _m.GravityMps2 * dt * dt * 2;
            if (around.Ground is { } ground && low < ground.At(y[0], y[1]) + reach * (Math.Abs(ground.SlopeX) + Math.Abs(ground.SlopeY))) return true;
            return around.Deck is { } deck && low < deck.CenterM.Z + deck.HalfLengthM * 0.5 + 0.5 && Math.Abs(y[0] - deck.CenterM.X) < deck.HalfLengthM + deck.HalfWidthM + reach && Math.Abs(y[1] - deck.CenterM.Y) < deck.HalfLengthM + deck.HalfWidthM + reach;
        }

        private static void Rotate(ReadOnlySpan<double> y, Vec3 v, out Vec3 r) => r = Turn(y[3], y[4], y[5], y[6], v);
        private static Vec3 Turn(double w, double x, double yy, double z, Vec3 v)
        {
            double l = w * w + x * x + yy * yy + z * z, s = 2 / l;
            var u = new Vec3(x, yy, z);
            var c = Vec3.Cross(u, v);
            return v + c * (s * w) + Vec3.Cross(u, c) * s;
        }

        private void Rates(ReadOnlySpan<double> y, Span<double> d, Vec3 forceBody, Vec3 torqueBody, double at, in PlantSurroundings a, double weight, ref Sums sums, bool first)
        {
            double qw = y[3], qx = y[4], qy = y[5], qz = y[6];
            Vec3 World(Vec3 v) => Turn(qw, qx, qy, qz, v);
            Vec3 ToBody(Vec3 v) => Turn(qw, -qx, -qy, -qz, v);
            var p = new Vec3(y[0], y[1], y[2]);
            var velocity = new Vec3(y[7], y[8], y[9]);
            var omega = new Vec3(y[10], y[11], y[12]);

            var actuator = World(forceBody);
            // A body in water whose volume nobody knows counts as neutral.
            var gravity = _m.Hull is null && _m.Medium is PlantMedium.Underwater or PlantMedium.WaterSurface ? Vec3.Zero : new Vec3(0, 0, -_m.MassKg * _m.GravityMps2);
            var relative = ToBody(velocity - a.FlowWorldMps);
            Vec3 drag, dragBody, buoyancy = Vec3.Zero, restoring = Vec3.Zero, damping = Resist(omega, _m.AngularLinearDragBody, _m.AngularQuadraticDragBody);
            double share = 0;
            if (_m is { Medium: PlantMedium.WaterSurface, Hull: { } hull })
            {
                double surface = a.SurfaceZ + a.SurfaceRateMps * at, draft = Math.Clamp(_draft + surface - p.Z, 0, hull.HeightM + _draft);
                share = draft / _draft;
                double rising = velocity.Z - a.SurfaceRateMps, wet = Math.Min(1, share);
                buoyancy = new(0, 0, _heaveK * draft);
                dragBody = Resist(new(relative.X, relative.Y, 0), _m.LinearDragBody, _m.QuadraticDragBody) * wet;
                drag = World(dragBody) + new Vec3(0, 0, -(_heaveC + _m.QuadraticDragBody.Z * Math.Abs(rising)) * rising * wet);
                // The hull turns until it stands upright on the water that it lies on.
                double l = Math.Sqrt(1 + a.SurfaceSlopeX * a.SurfaceSlopeX + a.SurfaceSlopeY * a.SurfaceSlopeY);
                var lean = ToBody(Vec3.Cross(World(new(0, 0, 1)), new Vec3(-a.SurfaceSlopeX / l, -a.SurfaceSlopeY / l, 1 / l)));
                restoring = new Vec3(_rollK * lean.X, _pitchK * lean.Y, 0) * wet;
                damping = new(-(_rollC + _m.AngularQuadraticDragBody.X * Math.Abs(omega.X)) * omega.X * wet, -(_pitchC + _m.AngularQuadraticDragBody.Y * Math.Abs(omega.Y)) * omega.Y * wet, damping.Z * wet);
            }
            else
            {
                dragBody = Resist(relative, _m.LinearDragBody, _m.QuadraticDragBody);
                if (_m is { Medium: PlantMedium.Underwater, Hull: { } body })
                {
                    share = Math.Clamp((a.SurfaceZ + a.SurfaceRateMps * at - p.Z + 0.5 * body.HeightM) / body.HeightM, 0, 1);
                    buoyancy = new(0, 0, body.FluidDensityKgM3 * body.DisplacedVolumeM3 * share * _m.GravityMps2);
                    restoring = Vec3.Cross(body.CenterOfBuoyancyM - _m.CenterOfMassM, ToBody(buoyancy));
                    dragBody *= share; // Air resists next to nothing.
                    damping *= share;
                }
                drag = World(dragBody);
            }

            Vec3 normal = Vec3.Zero, traction = Vec3.Zero, contactTorque = Vec3.Zero, onDeck = Vec3.Zero, deckTorque = Vec3.Zero;
            double slide = 0, roll = 0;
            int onGroundFeet = 0, onDeckFeet = 0;
            for (int i = Body; i < States; i++) d[i] = 0;
            if (_m.Gear is { } gear)
            {
                bool wheels = gear.WheelMassKg is > 0;
                bool parked = wheels && Math.Abs(forceBody.X) < 1e-9 && Math.Abs(torqueBody.Z) < 1e-9;
                for (int f = 0; f < Feet; f++)
                {
                    int s = Body + f * PerFoot;
                    double fx = f < 2 ? gear.HalfBaseM : -gear.HalfBaseM, fy = f % 2 == 0 ? gear.HalfTrackM : -gear.HalfTrackM;
                    var arm = new Vec3(fx, fy, gear.FootZ - RestCompressionM) - _m.CenterOfMassM;
                    var foot = p + World(new Vec3(fx, fy, gear.FootZ - RestCompressionM));
                    var footSpeed = velocity + World(Vec3.Cross(omega, arm));
                    var tread = new Vec3(y[s + 1], y[s + 2], y[s + 3]);
                    double rim = y[s], drive = 0;
                    if (wheels)
                    {
                        double wanted = forceBody.X / 4 - Math.Sign(fy) * torqueBody.Z / (4 * gear.HalfTrackM);
                        // A motor that already turns as fast as its voltage allows has no force left.
                        drive = wanted * rim > 0 && gear.FreeSpeedMps > 0 ? wanted * Math.Clamp((gear.FreeSpeedMps - Math.Abs(rim)) / (0.25 * gear.FreeSpeedMps), 0, 1) : wanted;
                    }
                    bool touches = false;
                    double height = double.NegativeInfinity, friction = 0, rolling = 0, hold = 0;
                    Vec3 up = default, under = default, deckArm = default;
                    if (a.Deck is { } deck)
                    {
                        var center = deck.CenterM + deck.VelocityWorldMps * at;
                        var r = foot - center;
                        var local = deck.Orientation.WorldToBody(r);
                        if (Math.Abs(local.X) <= deck.HalfLengthM && Math.Abs(local.Y) <= deck.HalfWidthM && local.Z > -0.25)
                        {
                            (up, deckArm, friction, hold) = (deck.Orientation.BodyToWorld(new Vec3(0, 0, 1)), r, deck.Friction, deck.ClampHoldN);
                            height = foot.Z - local.Z / Math.Max(0.2, up.Z);
                            under = deck.VelocityWorldMps + Vec3.Cross(deck.AngularVelocityWorldRad, r);
                            touches = true;
                        }
                    }
                    bool isDeck = touches;
                    if (!touches && a.Ground is { } ground)
                        (height, up, friction, rolling, touches) = (ground.At(foot.X, foot.Y), ground.Normal, ground.Friction, ground.RollingResistance, true);
                    double deep = touches ? (height - foot.Z) * up.Z : -1, load = 0;
                    if (touches && (deep > 0 || (hold > 0 && deep > -0.02)))
                    {
                        var over = footSpeed - under;
                        double closing = -Vec3.Dot(over, up);
                        load = Math.Max(-hold, _footK * deep + _footC * closing);
                        if (hold <= 0) load = Math.Max(0, load);
                    }
                    if (load != 0)
                    {
                        if (isDeck) onDeckFeet++; else onGroundFeet++;
                        var over = footSpeed - under;
                        var slip = over - up * Vec3.Dot(over, up);
                        var ahead = World(new Vec3(1, 0, 0));
                        ahead -= up * Vec3.Dot(ahead, up);
                        ahead *= 1 / Math.Max(1e-6, ahead.Length);
                        if (wheels) slip -= ahead * rim;
                        double pace = slip.Length, grip = friction * (SlidingShare + (1 - SlidingShare) * Math.Exp(-pace / SlidingSpeedMps)) * (hold > 0 ? hold + Math.Max(0, load) : load);
                        tread -= up * Vec3.Dot(tread, up);
                        var bend = slip - tread * (pace / TreadM + Math.Abs(rim) / ContactLengthM);
                        var push = tread * (-grip / TreadM) - bend * Math.Min(_treadC, grip / SlipEpsMps);
                        if (push.Length > grip) push *= grip / push.Length;
                        var bearing = up * load;
                        normal += bearing;
                        traction += push;
                        contactTorque += Vec3.Cross(arm, ToBody(bearing + push));
                        slide += Math.Max(0, -Vec3.Dot(push, slip));
                        (d[s + 1], d[s + 2], d[s + 3]) = (bend.X, bend.Y, bend.Z);
                        if (wheels)
                        {
                            double resist = rolling * load * Math.Tanh(rim / RollingEpsMps);
                            roll += resist * rim;
                            d[s] = parked ? -200 * rim : (drive - Vec3.Dot(push, ahead) - resist) / gear.WheelMassKg!.Value;
                        }
                        if (isDeck)
                        {
                            onDeck -= bearing + push;
                            deckTorque -= Vec3.Cross(deckArm, bearing + push);
                        }
                    }
                    else
                    {
                        (d[s + 1], d[s + 2], d[s + 3]) = (tread.X * -50, tread.Y * -50, tread.Z * -50);
                        if (wheels) d[s] = parked ? -200 * rim : drive / gear.WheelMassKg!.Value;
                    }
                }
            }
            // The drive of a wheeled vehicle acts through its tyres only.
            if (_m.Gear?.WheelMassKg is not null) actuator = Vec3.Zero;
            var net = actuator + a.ExternalForceWorldN + gravity + buoyancy + drag + normal + traction;
            var applied = _m.Gear?.WheelMassKg is null ? torqueBody : Vec3.Zero;
            var turning = applied + a.ExternalTorqueBodyNm + restoring + damping + contactTorque;
            var inertia = _m.InertiaKgM2;
            var gyro = Vec3.Cross(omega, new Vec3(inertia.X * omega.X, inertia.Y * omega.Y, inertia.Z * omega.Z));
            (d[0], d[1], d[2]) = (velocity.X, velocity.Y, velocity.Z);
            d[3] = 0.5 * (-qx * omega.X - qy * omega.Y - qz * omega.Z);
            d[4] = 0.5 * (qw * omega.X + qy * omega.Z - qz * omega.Y);
            d[5] = 0.5 * (qw * omega.Y - qx * omega.Z + qz * omega.X);
            d[6] = 0.5 * (qw * omega.Z + qx * omega.Y - qy * omega.X);
            (d[7], d[8], d[9]) = (net.X / _m.MassKg, net.Y / _m.MassKg, net.Z / _m.MassKg);
            (d[10], d[11], d[12]) = ((turning.X - gyro.X) / inertia.X, (turning.Y - gyro.Y) / inertia.Y, (turning.Z - gyro.Z) / inertia.Z);

            if (first) (sums.FirstForce, sums.FirstTorque) = (net, turning);
            sums.Actuator += actuator * weight; sums.External += a.ExternalForceWorldN * weight; sums.Gravity += gravity * weight; sums.Buoyancy += buoyancy * weight;
            sums.Drag += drag * weight; sums.Normal += normal * weight; sums.Traction += traction * weight; sums.Net += net * weight;
            sums.Restoring += restoring * weight; sums.Damping += damping * weight; sums.NetTorque += turning * weight;
            sums.OnDeck += onDeck * weight; sums.DeckTorque += deckTorque * weight;
            var through = World(relative);
            sums.DragW += weight * (Math.Max(0, -Vec3.Dot(drag, through)) + Math.Max(0, -Vec3.Dot(damping, omega)));
            sums.SlideW += weight * slide; sums.RollW += weight * roll;
            sums.WorkW += weight * (Vec3.Dot(actuator + a.ExternalForceWorldN, velocity) + Vec3.Dot(applied, omega));
            sums.Share += weight * share;
            (sums.Ground, sums.Deck) = (onGroundFeet, onDeckFeet);
        }
    }
}
