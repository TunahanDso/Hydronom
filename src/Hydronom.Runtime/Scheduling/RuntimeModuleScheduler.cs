using System.Diagnostics;

namespace Hydronom.Runtime.Scheduling;

/// <summary>
/// Hydronom runtime için deterministic multi-rate scheduler.
///
/// Bu sınıfın ilk ürün seviyesi hedefi:
/// - Tek thread üzerinde farklı modülleri farklı frekanslarda çalıştırmak.
/// - Her modülün jitter/deadline/overrun metriğini tutmak.
/// - Ana runtime loop'un 100 ms tek blok davranışından çıkmasını sağlamak.
/// - İleride dedicated-thread realtime host'a taşınabilecek sözleşmeyi korumak.
///
/// Bilinçli tercih:
/// İlk aşamada multi-thread yapılmaz. Çünkü Hydronom'da state, actuator,
/// telemetry ve scenario tarafında race condition üretmeden önce ölçülebilir
/// single-thread scheduler temelini kurmak gerekir.
/// </summary>
public sealed class RuntimeModuleScheduler
{
    private readonly List<RuntimeModuleSlot> _slots = new();
    private readonly object _lock = new();
    private readonly long? _initialTicks;
    private readonly bool _useDeterministicLogicalTime;

    private long _schedulerTickCount;

    public RuntimeModuleScheduler(long? initialTicks = null, bool useDeterministicLogicalTime = false)
    {
        _initialTicks = initialTicks;
        _useDeterministicLogicalTime = useDeterministicLogicalTime;
    }

    public IReadOnlyList<RuntimeModuleSlot> Slots
    {
        get
        {
            lock (_lock)
                return _slots.ToArray();
        }
    }

    public RuntimeModuleScheduler Register(
        RuntimeModuleKind kind,
        string name,
        RuntimeFrequencyProfile frequency,
        Func<
            RuntimeModuleTickContext,
            CancellationToken,
            ValueTask<RuntimeModuleTickResult>> tick)
    {
        var slot = new RuntimeModuleSlot(
            kind,
            name,
            frequency,
            tick,
            _initialTicks);

        lock (_lock)
        {
            if (_slots.Any(s =>
                    s.Kind == kind &&
                    string.Equals(s.Name, slot.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"Runtime scheduler module already registered: {kind}/{slot.Name}");
            }

            _slots.Add(slot);
        }

        return this;
    }

    public RuntimeModuleScheduler RegisterSync(
        RuntimeModuleKind kind,
        string name,
        RuntimeFrequencyProfile frequency,
        Func<RuntimeModuleTickContext, RuntimeModuleTickResult> tick)
    {
        if (tick is null)
            throw new ArgumentNullException(nameof(tick));

        return Register(
            kind,
            name,
            frequency,
            (context, _) => ValueTask.FromResult(tick(context)));
    }

    /// <summary>
    /// Şu anda zamanı gelmiş tüm modülleri çalıştırır.
    /// </summary>
    public ValueTask<int> TickDueAsync(CancellationToken ct) =>
        TickDueAsync(Stopwatch.GetTimestamp(), ct);

    /// <summary>
    /// Belirtilen monotonik tick zamanına göre zamanı gelmiş tüm modülleri çalıştırır
    /// (deterministik simülasyon / test yürütmesi için).
    /// </summary>
    public async ValueTask<int> TickDueAsync(long nowTicks, CancellationToken ct, DateTime? nowUtcOverride = null)
    {
        Interlocked.Increment(ref _schedulerTickCount);

        RuntimeModuleSlot[] snapshot;

        lock (_lock)
            snapshot = _slots.ToArray();

        var executed = 0;

        foreach (var slot in snapshot)
        {
            ct.ThrowIfCancellationRequested();

            if (await slot.TickIfDueAsync(nowTicks, ct, _useDeterministicLogicalTime, nowUtcOverride))
                executed++;
        }

        return executed;
    }

    /// <summary>
    /// Basit scheduler run loop.
    /// Program.cs ana döngüsüne entegre edilmeden önce smoke testlerde de kullanılabilir.
    /// </summary>
    public async Task RunAsync(
        TimeSpan idleDelay,
        CancellationToken ct)
    {
        if (idleDelay <= TimeSpan.Zero)
            idleDelay = TimeSpan.FromMilliseconds(1);

        while (!ct.IsCancellationRequested)
        {
            await TickDueAsync(ct);
            await Task.Delay(idleDelay, ct);
        }
    }

    /// <summary>Makes the given modules due at the next tick. Their period starts again from there.</summary>
    public void RequestImmediate(params RuntimeModuleKind[] kinds)
    {
        lock (_lock)
            foreach (var slot in _slots)
                if (kinds.Contains(slot.Kind)) slot.RequestImmediate();
    }

    public RuntimeSchedulerSnapshot Snapshot()
    {
        RuntimeModuleSlot[] snapshot;

        lock (_lock)
            snapshot = _slots.ToArray();

        return new RuntimeSchedulerSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            SchedulerTickCount = Interlocked.Read(ref _schedulerTickCount),
            ModuleCount = snapshot.Length,
            Modules = snapshot
                .Select(s => s.Snapshot())
                .ToArray()
        };
    }
}