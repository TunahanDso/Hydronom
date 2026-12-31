using Hydronom.Contracts;
using Hydronom.Simulation.Basin;

namespace Hydronom.FleetSim;

/// <summary>The whole land of a basin for a viewer: heights, cover and the flow of the river on an ordinary day.</summary>
public static class FleetLand
{
    public static FleetLandV1 Of(int seed)
    {
        var land = new RiverBasin(seed);
        static byte[] Bytes<T>(T[] v) where T : unmanaged => System.Runtime.InteropServices.MemoryMarshal.AsBytes(v.AsSpan()).ToArray();
        FleetLandGridV1 Grid((double MinM, double StepM, int N, float[] Z, byte[] Cover) g) => new(g.MinM, g.StepM, g.N, Bytes(g.Z.Select(z => (int)Math.Round(z * 100.0)).ToArray()), g.Cover);
        const double step = RiverBasin.FlowStepM;
        int n = (int)(2 * RiverBasin.FineHalfM / step) + 1;
        var flow = new short[2 * n * n];
        for (int i = 0; i < n * n; i++)
        {
            var (e, north) = land.MeanFlow(-RiverBasin.FineHalfM + i % n * step, -RiverBasin.FineHalfM + i / n * step);
            (flow[2 * i], flow[2 * i + 1]) = ((short)Math.Round(e * 1000), (short)Math.Round(north * 1000));
        }
        return new(seed, Grid(land.Middle()), Grid(land.Overview()), new(-RiverBasin.FineHalfM, step, n, Bytes(flow)));
    }
}
