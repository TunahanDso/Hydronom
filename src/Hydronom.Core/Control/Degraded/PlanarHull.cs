namespace Hydronom.Core.Control.Degraded;

/// <summary>A thruster that pushes level, at its place on the hull. The limits are what its drive accepts.</summary>
public readonly record struct LevelThruster(double X, double Y, double DirX, double DirY, double MinN, double MaxN)
{
    /// <summary>Moment about the vertical axis for each Newton.</summary>
    public double ArmM => X * DirY - Y * DirX;
}

/// <summary>Position east and north, heading in rad, velocity over ground and turn rate in rad/s.</summary>
public readonly record struct PlanarState(double X, double Y, double Yaw, double Vx, double Vy, double Rate);

/// <summary>What pushes the hull besides its thrusters: a force that is fixed to the earth, such as wind, and one that is fixed to the hull, such as a stuck drive.</summary>
public readonly record struct PlanarDisturbance(double WorldX, double WorldY, double BodyX = 0, double BodyY = 0, double MomentNm = 0);

/// <summary>Level motion of a hull with the mass and drag of its profile. The same equations as the simulated physics, without waves.</summary>
public sealed record PlanarHull(double MassKg, double InertiaKgM2, double SurgeLinear, double SurgeQuadratic, double SwayLinear, double SwayQuadratic, double YawLinear, double YawQuadratic)
{
    public bool IsKnown => MassKg > 0 && InertiaKgM2 > 0 && SurgeLinear > 0 && SwayLinear > 0 && YawLinear > 0;

    public PlanarState Step(in PlanarState s, double forceX, double forceY, double momentNm, in PlanarDisturbance d, double dt)
    {
        var (sin, cos) = Math.SinCos(s.Yaw);
        double u = cos * s.Vx + sin * s.Vy, v = -sin * s.Vx + cos * s.Vy;
        double fx = forceX + d.BodyX - (SurgeLinear + SurgeQuadratic * Math.Abs(u)) * u, fy = forceY + d.BodyY - (SwayLinear + SwayQuadratic * Math.Abs(v)) * v;
        double vx = s.Vx + dt * (cos * fx - sin * fy + d.WorldX) / MassKg, vy = s.Vy + dt * (sin * fx + cos * fy + d.WorldY) / MassKg;
        // The damping of the turn is stiff for a small hull, so it is taken at the end of the step.
        double rate = (s.Rate + dt * (momentNm + d.MomentNm) / InertiaKgM2) / (1 + dt * (YawLinear + YawQuadratic * Math.Abs(s.Rate)) / InertiaKgM2);
        return new(s.X + dt * vx, s.Y + dt * vy, s.Yaw + dt * rate, vx, vy, rate);
    }
}

/// <summary>Force ahead, force to port and turning moment that the working thrusters can give, and whether they can give them apart from each other.</summary>
public sealed record LevelAuthority(double MinSurgeN, double MaxSurgeN, double MinMomentNm, double MaxMomentNm, double FreeMomentPortNm, double FreeMomentStarboardNm, double StraightSurgeN)
{
    /// <summary>
    /// A hull can be steered when it can go straight ahead and turn both ways. It need not turn on the spot for that: a boat without reverse thrust does it while it
    /// moves. With one thruster beside the middle each push also turns the hull, so it can not go straight at all.
    /// </summary>
    public bool CanSteer => StraightSurgeN > 1 && MinMomentNm < -0.3 && MaxMomentNm > 0.3;

    /// <param name="shares">Share of the ordered thrust that each thruster gives.</param>
    public static LevelAuthority Of(IReadOnlyList<LevelThruster> thrusters, IReadOnlyList<double> shares)
    {
        ArgumentNullException.ThrowIfNull(thrusters);
        ArgumentNullException.ThrowIfNull(shares);
        double arms = thrusters.Count == 0 ? 0 : thrusters.Max(t => Math.Abs(t.ArmM));
        double Best(double surge, double moment, bool free)
        {
            // Greatest value of surge*Fx + moment*Mz. With `free` the forces ahead and aside have to add up to nothing; a Lagrange multiplier finds that.
            double At(double lx, double ly, out double fx, out double fy)
            {
                double sum = fx = fy = 0;
                for (int j = 0; j < thrusters.Count; j++)
                {
                    var t = thrusters[j];
                    double gain = shares[j] * (surge * t.DirX + moment * t.ArmM - lx * t.DirX - ly * t.DirY), n = gain > 1e-12 ? t.MaxN : gain < -1e-12 ? t.MinN : 0;
                    sum += gain * n;
                    fx += shares[j] * n * t.DirX;
                    fy += shares[j] * n * t.DirY;
                }
                return sum;
            }
            if (!free) return At(0, 0, out _, out _);
            // The dual is convex, so the least value over the multipliers is the answer. The arms bound them.
            double best = double.PositiveInfinity, reach = arms * Math.Abs(moment) + 1e-9;
            var (cx, cy, span) = (0.0, 0.0, reach);
            for (int round = 0; round < 12; round++, span *= 0.4)
            {
                var (bx, by) = (cx, cy);
                for (int i = -4; i <= 4; i++)
                    for (int k = -4; k <= 4; k++)
                    {
                        double value = At(cx + span * i / 4, cy + span * k / 4, out _, out _);
                        if (value < best - 1e-12) (best, bx, by) = (value, cx + span * i / 4, cy + span * k / 4);
                    }
                (cx, cy) = (bx, by);
            }
            return Math.Max(0, best);
        }
        // Greatest thrust ahead without a moment: the same dual with one multiplier, in 1/m.
        double Straight()
        {
            double At(double l) => Enumerable.Range(0, thrusters.Count).Sum(j =>
            {
                double gain = shares[j] * (thrusters[j].DirX - l * thrusters[j].ArmM);
                return gain * (gain > 0 ? thrusters[j].MaxN : thrusters[j].MinN);
            });
            // The value is convex and has its corners where a gain changes its sign.
            return Math.Max(0, thrusters.Where(t => Math.Abs(t.ArmM) > 1e-6).Select(t => At(t.DirX / t.ArmM)).Append(At(0)).Min());
        }
        return new(-Best(-1, 0, false), Best(1, 0, false), -Best(0, -1, false), Best(0, 1, false), Best(0, 1, true), Best(0, -1, true), Straight());
    }
}
