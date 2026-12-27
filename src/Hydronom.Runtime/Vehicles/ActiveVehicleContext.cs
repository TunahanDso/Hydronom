using Hydronom.Core.Control;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Views;

namespace Hydronom.Runtime.Vehicles
{
    /// <summary>
    /// Runtime içinde aktif seçilmiş aracı ve ondan türetilmiş kabiliyet/ikiz görünümlerini taşır.
    ///
    /// Bu context:
    /// - Runtime startup
    /// - ScenarioRuntime
    /// - PlatformControlModule
    /// - SingleDecisionChain / MissionObservabilityGate
    /// - GroundStation/Fleet
    /// tarafları arasında köprü görevi görür.
    /// </summary>
    public sealed class ActiveVehicleContext
    {
        public VehicleProfile? Profile { get; private set; }

        public VehicleCapabilityProfile CapabilityProfile { get; private set; } =
            VehicleCapabilityProfile.Unknown;

        public VehicleCapabilityView? CapabilityView { get; private set; }

        public VehicleDigitalTwinView? DigitalTwinView { get; private set; }

        public string ProfileDigest =>
            CapabilityView?.ProfileDigest ?? "no-active-profile";

        public string VehicleId =>
            Profile?.VehicleId ?? "unknown-vehicle";

        public string ProfileId =>
            Profile?.ProfileId ?? "unknown_vehicle_profile";

        public VehiclePlatformKind PlatformKind =>
            Profile?.PlatformKind ?? VehiclePlatformKind.Unknown;

        public bool HasProfile => Profile is not null;

        public bool IsUnderwater =>
            Profile?.IsUnderwater == true;

        public bool IsMiniRov =>
            Profile?.IsMiniRov == true;

        public void SetProfile(
            VehicleProfile? profile,
            IReadOnlyList<ConfigOverrideRecord>? configOverrides = null)
        {
            if (profile is null)
            {
                Clear();
                return;
            }

            var sanitized = profile.Sanitized();
            Profile = sanitized;

            CapabilityView = VehicleProfileViewProjector.ProjectCapabilityView(sanitized, configOverrides);
            DigitalTwinView = VehicleProfileViewProjector.ProjectDigitalTwinView(sanitized, configOverrides);
            CapabilityProfile = CapabilityView.CapabilityProfile;
        }

        public void Clear()
        {
            Profile = null;
            CapabilityView = null;
            DigitalTwinView = null;
            CapabilityProfile = VehicleCapabilityProfile.Unknown;
        }

        public string BuildSummary()
        {
            if (Profile is null)
                return "ACTIVE_VEHICLE none";

            var shortDigest = ProfileDigest.Length > 12 ? ProfileDigest[..12] : ProfileDigest;
            return
                $"ACTIVE_VEHICLE vehicleId={Profile.VehicleId} " +
                $"profileId={Profile.ProfileId} " +
                $"digest={shortDigest} " +
                $"platform={Profile.PlatformKind} " +
                $"underwater={Profile.IsUnderwater} " +
                $"miniRov={Profile.IsMiniRov} " +
                $"thrusters={Profile.HasActiveThrusters} " +
                $"depthSensor={Profile.HasDepthSensor} " +
                $"camera={Profile.HasCamera} " +
                $"capability={CapabilityProfile.Summary}";
        }
    }
}