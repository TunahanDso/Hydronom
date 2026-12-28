using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.Actuators;

namespace Hydronom.Runtime.Vehicles
{
    /// <summary>
    /// VehicleProfile.Actuation tanımlarını kayıpsız ve platformdan bağımsız biçimde
    /// Runtime ActuatorManager itici tanımlarına dönüştürür.
    ///
    /// Her iticinin:
    /// - PositionM
    /// - Direction
    /// - MaxForwardThrustN
    /// - MaxReverseThrustN
    /// - CanReverse
    /// - Channel
    /// bilgileri doğrudan aktarılır; sabit 22 N veya sessiz geometri fallback'i uygulanmaz.
    /// </summary>
    public static class VehicleProfileActuationMapper
    {
        public static ThrusterDesc[] ToThrusterDescriptions(VehicleProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            VehicleProfileValidator.ValidateAndThrow(profile);

            if (!profile.Actuation.Enabled)
                return Array.Empty<ThrusterDesc>();

            var activeThrusters = profile.Actuation.ActiveThrusters;
            if (activeThrusters.Count == 0 && profile.Actuation.HasSailAuthority && profile.Actuation.HasRudderAuthority)
                return Array.Empty<ThrusterDesc>();
            if (activeThrusters.Count == 0)
            {
                throw new InvalidOperationException(
                    $"VehicleProfile '{profile.ProfileId}' has Actuation.Enabled=true but defines no active thrusters.");
            }

            var usedChannels = new HashSet<int>();
            var result = new ThrusterDesc[activeThrusters.Count];

            for (var index = 0; index < activeThrusters.Count; index++)
            {
                var thruster = activeThrusters[index];
                var channel = ParseThrusterChannel(thruster.Channel, index);

                if (!usedChannels.Add(channel))
                {
                    throw new InvalidOperationException(
                        $"VehicleProfile '{profile.ProfileId}' defines duplicate resolved actuator channel {channel} (thruster '{thruster.Id}', raw channel '{thruster.Channel}').");
                }

                var canReverse = thruster.CanReverse && thruster.MaxReverseThrustN > 0.0;
                var maxForwardN = thruster.MaxForwardThrustN;
                var maxReverseN = canReverse ? thruster.MaxReverseThrustN : 0.0;

                if (!double.IsFinite(maxForwardN) || maxForwardN <= 0.0)
                {
                    throw new InvalidOperationException(
                        $"VehicleProfile '{profile.ProfileId}' thruster '{thruster.Id}' has invalid MaxForwardThrustN ({maxForwardN}).");
                }

                if (!double.IsFinite(maxReverseN) || maxReverseN < 0.0)
                {
                    throw new InvalidOperationException(
                        $"VehicleProfile '{profile.ProfileId}' thruster '{thruster.Id}' has invalid MaxReverseThrustN ({maxReverseN}).");
                }

                result[index] = new ThrusterDesc(
                    Id: thruster.Id.Trim(),
                    Channel: channel,
                    Position: thruster.PositionM,
                    ForceDir: thruster.Direction,
                    Reversed: false,
                    CanReverse: canReverse,
                    MaxForwardThrustN: maxForwardN,
                    MaxReverseThrustN: maxReverseN,
                    ReactionTorquePerNewtonM: thruster.ReactionTorquePerNewtonM);
            }

            return result;
        }

        public static ActuatorManager CreateActuatorManager(
            VehicleProfile profile,
            IMotorController? motorController = null,
            ITimeSource? timeSource = null)
        {
            var thrusters = ToThrusterDescriptions(profile);
            var manager = new ActuatorManager(
                thrusters,
                motorController ?? new MockMotorController(),
                timeSource);

            if (thrusters.Length > 0)
            {
                var maxForward = thrusters.Max(t => t.MaxForwardThrustN ?? 0.0);
                if (double.IsFinite(maxForward) && maxForward > 0.0)
                    manager.MaxThrustN = maxForward;
            }

            return manager;
        }

        internal static int ParseThrusterChannel(string? rawChannel, int fallback)
        {
            if (string.IsNullOrWhiteSpace(rawChannel))
                return fallback;

            var raw = rawChannel.Trim();

            if (int.TryParse(raw, out var direct) && direct >= 0)
                return direct;

            var digits = new string(raw.Where(char.IsDigit).ToArray());

            if (int.TryParse(digits, out var parsed) && parsed >= 0)
                return parsed;

            return fallback;
        }
    }
}
