namespace Hydronom.Studio.Client.Simulation;

/// <summary>
/// Display time over a recorded run. Live view trails the newest sample by one tick so that drawing always
/// interpolates between two recorded samples and never extrapolates.
/// </summary>
public sealed class PlaybackHead
{
    public double Seconds { get; private set; }
    public bool Following { get; private set; } = true;
    public bool Playing { get; private set; }

    public void Reset(bool following) { Seconds = 0; Following = following; Playing = false; }
    public void Follow() { Following = true; Playing = false; }
    public void Hold() { Following = false; Playing = false; }

    public void Seek(double seconds, double end)
    {
        Hold();
        Seconds = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, end) : 0;
    }

    public void Play(double end)
    {
        Following = false;
        Playing = true;
        if (Seconds >= end - 1e-6) Seconds = 0;
    }

    public void Advance(double wallSeconds, double end, double factor, bool running)
    {
        if (Playing)
        {
            Seconds = Math.Min(end, Seconds + wallSeconds * factor);
            if (Seconds >= end) Playing = false;
        }
        else if (Following)
        {
            if (!running || factor <= 0) { Seconds = end; return; }
            double target = Math.Max(0, end - SimulationRun.TickSeconds);
            double next = Seconds + wallSeconds * factor;
            // Clock drift is removed gradually; a gap larger than half a second of motion is closed at once.
            next = Math.Abs(target - next) > 0.5 * Math.Max(1, factor) ? target : next + (target - next) * Math.Min(1, wallSeconds * 4);
            Seconds = Math.Clamp(Math.Max(next, Seconds), 0, end);
        }
    }
}
