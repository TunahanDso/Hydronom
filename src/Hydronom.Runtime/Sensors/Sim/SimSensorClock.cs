using System.Diagnostics;
using Hydronom.Core.Time;

namespace Hydronom.Runtime.Sensors.Sim;

/// <summary>
/// Simülasyon ve replay sensörleri için ortak zaman adaptörü.
///
/// Ortak <see cref="ITimeSource"/> sözleşmesi üzerine kuruludur; ikinci bir bağımsız saat
/// sistemi oluşturmaz:
/// - Parametresiz kurulumda geriye dönük uyumluluk için gerçek zamanlı <see cref="SystemTimeSource"/>
///   ve yerel stopwatch kullanır.
/// - Dışarıdan <see cref="DeterministicSimulationClock"/> (Simulation veya Replay) verildiğinde
///   duvar saatine (DateTime.UtcNow / Stopwatch) hiç dokunmadan paylaşılan deterministik zaman
///   eksenini tüm sensörlere taşır.
/// </summary>
public sealed class SimSensorClock
{
    private readonly ITimeSource _timeSource;
    private readonly bool _ownsLocalStopwatch;
    private readonly Stopwatch? _watch;
    private DateTimeOffset _startedUtc;

    public SimSensorClock()
        : this(new SystemTimeSource(), ownsLocalStopwatch: true)
    {
    }

    public SimSensorClock(ITimeSource timeSource)
        : this(timeSource ?? throw new ArgumentNullException(nameof(timeSource)), ownsLocalStopwatch: false)
    {
    }

    private SimSensorClock(ITimeSource timeSource, bool ownsLocalStopwatch)
    {
        _timeSource = timeSource;
        _ownsLocalStopwatch = ownsLocalStopwatch;
        if (_ownsLocalStopwatch)
        {
            _watch = new Stopwatch();
            _startedUtc = new DateTimeOffset(_timeSource.UtcNow, TimeSpan.Zero);
        }
        else
        {
            _startedUtc = new DateTimeOffset(_timeSource.EpochUtc, TimeSpan.Zero);
        }
    }

    public ITimeSource TimeSource => _timeSource;

    public TimeDomainKind Domain => _timeSource.Domain;

    public bool IsRealWallClock => _timeSource.IsRealWallClock;

    public bool IsRunning => _ownsLocalStopwatch
        ? _watch!.IsRunning
        : !_timeSource.IsPaused;

    public DateTimeOffset StartedUtc => _ownsLocalStopwatch
        ? _startedUtc
        : new DateTimeOffset(_timeSource.EpochUtc, TimeSpan.Zero);

    /// <summary>
    /// Zaman kaynağının başlangıcından itibaren geçen monotonik süre.
    /// </summary>
    public TimeSpan Elapsed => _ownsLocalStopwatch
        ? _watch!.Elapsed
        : _timeSource.Elapsed;

    /// <summary>
    /// Aktif zaman alanındaki UTC zaman damgası.
    /// Simülasyon/replay alanlarında gerçek duvar saati değil, mantıksal zaman çizelgesidir.
    /// </summary>
    public DateTime CurrentTimestampUtc => _ownsLocalStopwatch
        ? (_watch!.IsRunning ? (_startedUtc + _watch.Elapsed).UtcDateTime : _timeSource.UtcNow)
        : _timeSource.UtcNow;

    /// <summary>
    /// Geriye dönük uyumlu DateTimeOffset görünümü.
    /// </summary>
    public DateTimeOffset NowUtc => new(CurrentTimestampUtc, TimeSpan.Zero);

    public void Start()
    {
        if (!_ownsLocalStopwatch)
        {
            return;
        }

        _startedUtc = new DateTimeOffset(_timeSource.UtcNow, TimeSpan.Zero);
        _watch!.Restart();
    }

    public void Stop()
    {
        if (!_ownsLocalStopwatch)
        {
            return;
        }

        _watch!.Stop();
    }

    public void Reset()
    {
        if (!_ownsLocalStopwatch)
        {
            return;
        }

        _startedUtc = new DateTimeOffset(_timeSource.UtcNow, TimeSpan.Zero);
        _watch!.Restart();
    }
}
