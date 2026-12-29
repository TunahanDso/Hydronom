using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <param name="InSeconds">Time until the closest approach.</param>
/// <param name="HorizontalM">Horizontal distance there, from hull to hull.</param>
/// <param name="GiveWay">True when this vehicle has to act.</param>
public readonly record struct SeparationConflict(string PeerId, double InSeconds, double HorizontalM, double VerticalM, bool GiveWay, Vec3 PeerPosition);

/// <summary>
/// Compares the expected ways of two vehicles. Both sides compute the same from the same tracks, so they agree on who gives way without asking.
/// The rank comes from the freedom of motion: whoever can move in more directions gives way to whoever can move in fewer.
/// </summary>
public static class FleetSeparation
{
    public const double HorizonSeconds = 45;

    /// <summary>Aircraft give way to everything, submerged vehicles to vessels at the surface, which can neither climb nor dive.</summary>
    public static int RankOf(bool controlsHeight, bool poweredLift) => poweredLift ? 0 : controlsHeight ? 1 : 2;

    /// <param name="staleSeconds">A track older than this is no basis for a prediction, but its uncertainty still counts.</param>
    public static SeparationConflict? Check(VehicleTrack own, VehicleTrack peer, double nowSeconds, double minHorizontalM, double minVerticalM, double staleSeconds = 20)
    {
        if (own.VehicleId == peer.VehicleId || nowSeconds - peer.AtSeconds > staleSeconds) return null;
        // An old track may be off by what the vehicle could have done since.
        double reach = minHorizontalM + own.RadiusM + peer.RadiusM + own.PositionStdM + peer.PositionStdM + 0.1 * peer.Velocity.Length * (nowSeconds - peer.AtSeconds);
        double tall = minVerticalM + own.HalfHeightM + peer.HalfHeightM;
        SeparationConflict? worst = null;
        for (double t = 0; t <= HorizonSeconds; t += 1)
        {
            var (a, b) = (own.At(nowSeconds + t), peer.At(nowSeconds + t));
            double h = Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2)), v = Math.Abs(a.Z - b.Z);
            if (h >= reach || v >= tall) continue;
            double gap = h - own.RadiusM - peer.RadiusM;
            if (worst is { } w && w.HorizontalM <= gap) continue;
            worst = new(peer.VehicleId, t, gap, v, MustGiveWay(own, peer), b);
        }
        return worst;
    }

    public static bool MustGiveWay(VehicleTrack own, VehicleTrack peer) =>
        own.Rank != peer.Rank ? own.Rank < peer.Rank : string.CompareOrdinal(own.VehicleId, peer.VehicleId) > 0;
}
