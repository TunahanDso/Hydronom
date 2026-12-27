using System;
using System.Collections.Generic;
using Hydronom.Core.Control;

namespace Hydronom.Runtime.Control
{
    /// <summary>
    /// Active single-writer lease granting exclusive actuation ownership for one vehicle within a session.
    /// </summary>
    public sealed class ActuationWriterLease : IDisposable
    {
        private readonly VehicleActuationWriterRegistry _owner;
        private bool _disposed;

        internal ActuationWriterLease(
            VehicleActuationWriterRegistry owner,
            string vehicleId,
            string writerId,
            HydronomExecutionMode mode,
            ActuationWriterKind writerKind,
            bool accessesPhysicalIo)
        {
            _owner = owner;
            VehicleId = vehicleId;
            WriterId = writerId;
            Mode = mode;
            WriterKind = writerKind;
            AccessesPhysicalIo = accessesPhysicalIo;
        }

        public string VehicleId { get; }
        public string WriterId { get; }
        public HydronomExecutionMode Mode { get; }
        public ActuationWriterKind WriterKind { get; }
        public bool AccessesPhysicalIo { get; }
        public bool IsActive => !_disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _owner.Release(VehicleId, this);
        }
    }

    /// <summary>
    /// Enforces Master Roadmap V2 §04 invariants at runtime (HYD-B01):
    /// - Single execution mode per Runtime session.
    /// - At most one active actuation writer per vehicle.
    /// - Zero physical I/O writers in any simulation, replay, or shadow mode.
    /// - C# reference marine allocation is strictly isolated to ReferenceSil.
    /// </summary>
    public sealed class VehicleActuationWriterRegistry
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, ActuationWriterLease> _activeByVehicle =
            new(StringComparer.OrdinalIgnoreCase);

        public VehicleActuationWriterRegistry(HydronomExecutionMode mode)
        {
            Policy = ExecutionBoundaryPolicy.GetPolicy(mode);
            Mode = mode;
        }

        public HydronomExecutionMode Mode { get; }

        public ExecutionModePolicy Policy { get; }

        public int ActiveWriterCount
        {
            get
            {
                lock (_gate)
                    return _activeByVehicle.Count;
            }
        }

        public bool HasActiveWriter(string vehicleId)
        {
            if (string.IsNullOrWhiteSpace(vehicleId))
                return false;

            lock (_gate)
                return _activeByVehicle.ContainsKey(vehicleId.Trim());
        }

        public ActuationWriterLease AcquireWriter(
            string vehicleId,
            string writerId,
            ActuationWriterKind writerKind,
            bool accessesPhysicalIo = false)
        {
            if (string.IsNullOrWhiteSpace(vehicleId))
                throw new ArgumentException("VehicleId is required to acquire an actuation writer lease.", nameof(vehicleId));
            if (string.IsNullOrWhiteSpace(writerId))
                throw new ArgumentException("WriterId is required to acquire an actuation writer lease.", nameof(writerId));

            ExecutionBoundaryPolicy.ValidateWriterRegistration(Mode, writerKind, accessesPhysicalIo);

            var normalizedVehicleId = vehicleId.Trim();
            var normalizedWriterId = writerId.Trim();

            lock (_gate)
            {
                if (_activeByVehicle.TryGetValue(normalizedVehicleId, out var existing))
                {
                    throw new InvalidOperationException(
                        $"DUPLICATE_ACTUATION_WRITER: Vehicle '{normalizedVehicleId}' already has an active writer " +
                        $"'{existing.WriterId}' ({existing.WriterKind}) in mode '{Mode}'. " +
                        $"Rejected second writer '{normalizedWriterId}' ({writerKind}).");
                }

                var lease = new ActuationWriterLease(
                    owner: this,
                    vehicleId: normalizedVehicleId,
                    writerId: normalizedWriterId,
                    mode: Mode,
                    writerKind: writerKind,
                    accessesPhysicalIo: accessesPhysicalIo);

                _activeByVehicle[normalizedVehicleId] = lease;
                return lease;
            }
        }

        internal void Release(string vehicleId, ActuationWriterLease lease)
        {
            lock (_gate)
            {
                if (_activeByVehicle.TryGetValue(vehicleId, out var existing) && ReferenceEquals(existing, lease))
                    _activeByVehicle.Remove(vehicleId);
            }
        }
    }
}
