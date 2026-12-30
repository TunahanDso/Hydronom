using Hydronom.Core.Domain;

namespace Hydronom.Runtime.Actuators;

/// <summary>
/// What the simulated drives do with their orders. Without a fault the thrust of the allocation acts unchanged. A fault stands between the order and the
/// physics only: the autonomy sees it in the motion of the vehicle, as on a real one, and reads nothing here.
/// </summary>
public sealed class SimulatedDrives
{
    /// <param name="Share">Share of the order that the drive gives.</param>
    /// <param name="StuckN">Thrust that it gives whatever it is told. Null when it is not stuck.</param>
    /// <param name="DelayS">Time from the order to the thrust.</param>
    private sealed record Fault(double Share, double? StuckN, double DelayS);

    private readonly Dictionary<int, Fault> _faults = [];
    private readonly Dictionary<int, Queue<(double At, double N)>> _late = [];
    private readonly Dictionary<int, double> _held = [];
    private double _now;

    public bool AnyFault => _faults.Count > 0;

    /// <summary>Sets the faults of this moment. A stuck drive without a value keeps the thrust that it gives when the fault begins.</summary>
    public void Set(int index, double share, bool stuck, double? stuckN, double delayS)
    {
        if (!double.IsFinite(share) || share is < 0 or > 1 || !double.IsFinite(delayS) || delayS is < 0 or > 10) throw new ArgumentOutOfRangeException(nameof(share));
        _faults[index] = new(share, stuck ? stuckN ?? (_faults.TryGetValue(index, out var was) && was.StuckN is { } old ? old : _held.GetValueOrDefault(index)) : null, delayS);
    }

    public void Clear(int index)
    {
        _faults.Remove(index);
        _late.Remove(index);
    }

    /// <summary>Force and moment on the hull. <paramref name="ordered"/> holds zeros while nothing drives the vehicle.</summary>
    /// <param name="assumesLoss">The allocation counts on less than its orders. What it reports is then a belief of the vehicle, and a belief moves no hull.</param>
    public (Vec3 Force, Vec3 Torque) Apply(IReadOnlyList<Thruster> thrusters, IReadOnlyList<double> ordered, Vec3 orderedForce, Vec3 orderedTorque, double dt, bool assumesLoss = false)
    {
        _now += dt;
        if (_faults.Count == 0 && !assumesLoss)
        {
            for (int i = 0; i < ordered.Count; i++) _held[i] = ordered[i];
            return (orderedForce, orderedTorque);
        }
        var (force, torque) = (Vec3.Zero, Vec3.Zero);
        for (int i = 0; i < thrusters.Count; i++)
        {
            double n = i < ordered.Count ? ordered[i] : 0;
            if (_faults.TryGetValue(i, out var fault))
            {
                if (fault.DelayS > 0)
                {
                    if (!_late.TryGetValue(i, out var queue)) _late[i] = queue = new();
                    queue.Enqueue((_now + fault.DelayS, n));
                    n = _held.GetValueOrDefault(i);
                    while (queue.Count > 0 && queue.Peek().At <= _now + 1e-9) n = queue.Dequeue().N;
                    _held[i] = n;
                }
                n = fault.StuckN ?? n * fault.Share;
            }
            else _held[i] = n;
            var (f, at) = (thrusters[i].ForceDir * n, thrusters[i].Position);
            force += f;
            torque += new Vec3(at.Y * f.Z - at.Z * f.Y, at.Z * f.X - at.X * f.Z, at.X * f.Y - at.Y * f.X) + thrusters[i].ForceDir * (thrusters[i].ReactionTorquePerNewtonM * n);
        }
        return (force, torque);
    }
}
