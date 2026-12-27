using System;
using System.Collections.Generic;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Fleet;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Safety;
using Hydronom.Core.Vehicles.Sensors;

namespace Hydronom.Core.Vehicles
{
    /// <summary>
    /// Hydronom'un typed ve birleşik araç profil modelidir.
    ///
    /// Senaryo runtime, simülasyon, ground station, control ve safety katmanları
    /// aracı bu model üzerinden tanır.
    ///
    /// Amaç:
    /// - Araç değiştirmek sadece geometry değiştirmek olmasın.
    /// - Aracın fiziksel gerçekliği, sensörleri, aktüatörleri, limitleri,
    ///   ortam uyumluluğu ve filo rolü tek bir profil üzerinden gelsin.
    /// </summary>
    public sealed record VehicleProfile(
        VehicleProfileManifest Manifest,
        VehicleIdentityProfile Identity,
        VehiclePhysicalProfile Physical,
        VehicleActuationProfile Actuation,
        VehicleSensorProfile Sensors,
        VehicleSimulationProfile Simulation,
        VehicleSafetyProfile Safety,
        VehicleFleetRoleProfile? FleetRole,
        VehicleParentChildLinkProfile? ParentChildLink)
    {
        public string ProfileId => Identity.ProfileId;
        public string VehicleId => Identity.VehicleId;
        public string DisplayName => Identity.DisplayName;
        public VehiclePlatformKind PlatformKind => Identity.PlatformKind;

        public bool IsUnderwater =>
            PlatformKind is VehiclePlatformKind.UnderwaterVehicle or VehiclePlatformKind.MiniRov;

        public bool IsSurface =>
            PlatformKind == VehiclePlatformKind.SurfaceVessel;

        public bool IsMiniRov =>
            PlatformKind == VehiclePlatformKind.MiniRov;

        public bool IsFleetChild =>
            ParentChildLink is not null &&
            !string.IsNullOrWhiteSpace(ParentChildLink.ParentVehicleId);

        public bool CanCarryChildVehicle =>
            FleetRole is not null &&
            FleetRole.CanCarryChildVehicle;

        public bool HasActiveThrusters =>
            Actuation is not null &&
            Actuation.HasAnyActiveThruster;

        public bool HasDepthSensor =>
            Sensors is not null &&
            Sensors.HasDepthSensor;

        public bool HasCamera =>
            Sensors is not null &&
            Sensors.HasCamera;

        public bool SupportsUnderwaterPhysics =>
            IsUnderwater &&
            Simulation is not null &&
            Simulation.IsUnderwater;

        public VehicleProfile Sanitized()
        {
            return this with
            {
                Manifest = (Manifest ?? VehicleProfileManifest.Empty).Sanitized(),
                Identity = (Identity ?? VehicleIdentityProfile.Unknown).Sanitized(),
                Physical = (Physical ?? VehiclePhysicalProfile.Unknown).Sanitized(),
                Actuation = (Actuation ?? VehicleActuationProfile.Empty).Sanitized(),
                Sensors = (Sensors ?? VehicleSensorProfile.Empty).Sanitized(),
                Simulation = (Simulation ?? VehicleSimulationProfile.Unknown).Sanitized(),
                Safety = (Safety ?? VehicleSafetyProfile.Conservative).Sanitized(),
                FleetRole = FleetRole?.Sanitized(),
                ParentChildLink = ParentChildLink?.Sanitized()
            };
        }

        public VehicleProfileValidationResult Validate()
        {
            return VehicleProfileValidator.Validate(this);
        }
    }
}