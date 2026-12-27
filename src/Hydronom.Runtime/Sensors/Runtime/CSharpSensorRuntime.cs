using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Diagnostics;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Time;
using Hydronom.Runtime.Sensors.Supervision;

namespace Hydronom.Runtime.Sensors.Runtime;

/// <summary>
/// Hydronom'un ana C# sensör runtime'ı.
/// Backend'leri açar, okur, health/capability toplar.
/// </summary>
public sealed class CSharpSensorRuntime : ISensorRuntime
{
    private readonly List<ISensorBackend> _backends = new();
    private readonly object _backendsLock = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SensorRuntimeOptions _options;
    private readonly SensorSupervisor _supervisor = new();
    private readonly ITimeSource _timeSource;

    private volatile bool _isRunning;

    /// <summary>
    /// Runtime'a kayıtlı backend sayısı.
    ///
    /// Bu bilgi özellikle auto-wiring testlerinde önemlidir.
    /// Örneğin CSharpPrimary + default sim sensörler açıkken beklenen başlangıç değeri genelde 2'dir:
    /// - sim_imu
    /// - sim_gps
    /// </summary>
    public int BackendCount
    {
        get
        {
            lock (_backendsLock)
                return _backends.Count;
        }
    }

    /// <summary>
    /// Runtime içinde en az bir backend kayıtlı mı?
    ///
    /// CSharpPrimary modda bu değer false ise selector/builder/registry hattında bağlantı eksik olabilir.
    /// </summary>
    public bool HasBackends => BackendCount > 0;

    public CSharpSensorRuntime(
        SensorRuntimeOptions? options = null,
        ITimeSource? timeSource = null)
    {
        _options = (options ?? SensorRuntimeOptions.Default()).CloneValidated();
        _timeSource = timeSource ?? SystemTimeSource.Shared;
    }

    public ITimeSource TimeSource => _timeSource;

    public SensorRuntimeMode Mode => SensorRuntimeMode.CSharpPrimary;

    public bool IsRunning => _isRunning;

    public SensorCapabilitySet Capabilities
    {
        get
        {
            var set = SensorCapabilitySet.Empty;

            foreach (var backend in SnapshotBackends())
            {
                foreach (var capability in backend.Capabilities.Sanitized().Capabilities)
                    set = set.AddOrUpdate(capability);
            }

            return set.Sanitized();
        }
    }

    public void AddBackend(ISensorBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var sensorId = backend.Identity.SensorId?.Trim();
        if (string.IsNullOrWhiteSpace(sensorId))
            throw new ArgumentException("Sensor backend must declare a non-empty SensorId.", nameof(backend));

        lock (_backendsLock)
        {
            if (_isRunning)
                throw new InvalidOperationException("Cannot add sensor backends while CSharpSensorRuntime is running.");
            if (_backends.Any(existing => string.Equals(existing.Identity.SensorId, sensorId, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Duplicate sensor backend id '{sensorId}'.", nameof(backend));
            _backends.Add(backend);
        }
    }

    public ValueTask StartAsync(CancellationToken cancellationToken = default)
    {
        return StartInternalAsync(cancellationToken);
    }

    public async ValueTask StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _isRunning = false;
            var backends = SnapshotBackends();
            var closeToken = cancellationToken.IsCancellationRequested ? CancellationToken.None : cancellationToken;
            for (int i = backends.Length - 1; i >= 0; i--)
            {
                try
                {
                    await backends[i].CloseAsync(closeToken).ConfigureAwait(false);
                }
                catch
                {
                    // Kapatma sırasında tek backend hatası diğer backend'lerin kapanmasını engellememeli.
                }
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public ValueTask<IReadOnlyList<SensorSample>> ReadBatchAsync(CancellationToken cancellationToken = default)
    {
        return ReadBatchInternalAsync(cancellationToken);
    }

    public SensorRuntimeHealth GetHealth()
    {
        var health = SnapshotBackends()
            .Select(x => x.GetHealthSnapshot())
            .ToArray();

        return _supervisor.Evaluate(Mode, health, _timeSource.UtcNow);
    }

    private ISensorBackend[] SnapshotBackends()
    {
        lock (_backendsLock)
            return _backends.ToArray();
    }

    private async ValueTask StartInternalAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_isRunning)
                return;

            var backends = SnapshotBackends();
            var opened = new List<ISensorBackend>(backends.Length);
            try
            {
                foreach (var backend in backends)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await backend.OpenAsync(cancellationToken).ConfigureAwait(false);
                    opened.Add(backend);
                }
                _isRunning = true;
            }
            catch
            {
                _isRunning = false;
                for (int i = opened.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        await opened[i].CloseAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Rollback best-effort close so no earlier backend leaks open.
                    }
                }
                throw;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async ValueTask<IReadOnlyList<SensorSample>> ReadBatchInternalAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var samples = new List<SensorSample>();

            if (!_isRunning)
                return samples;

            foreach (var backend in SnapshotBackends())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var sample = await backend.ReadAsync(cancellationToken).ConfigureAwait(false);

                    if (sample.HasValue && sample.Value.IsValid &&
                        !sample.Value.IsStale(_options.StaleSampleMs, _timeSource.UtcNow))
                        samples.Add(sample.Value.Sanitized());
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // İlk geçişte backend hatasını sample'a çevirmiyoruz.
                    // Health snapshot zaten backend durumunu açıklayacak.
                }
            }

            return samples;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }
}