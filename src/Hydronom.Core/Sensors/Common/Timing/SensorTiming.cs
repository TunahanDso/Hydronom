using System;
using Hydronom.Core.Time;

namespace Hydronom.Core.Sensors.Common.Timing
{
    /// <summary>
    /// Tek bir sensor sample'ın zamanlama bilgisi.
    ///
    /// CaptureUtc: sensör verisinin fiziksel/gerçek yakalanma zamanı.
    /// ReceiveUtc: runtime'ın sample'ı aldığı zaman.
    /// PublishUtc: sample'ın üst katmana yayınlandığı zaman.
    /// </summary>
    public readonly record struct SensorTiming(
        DateTime CaptureUtc,
        DateTime ReceiveUtc,
        DateTime PublishUtc,
        double CaptureAgeMs,
        double ReceiveToPublishMs,
        double TargetRateHz,
        double EffectiveRateHz
    )
    {
        public bool HasOrderedUtc =>
            CaptureUtc != default && CaptureUtc.Kind == DateTimeKind.Utc &&
            ReceiveUtc != default && ReceiveUtc.Kind == DateTimeKind.Utc &&
            PublishUtc != default && PublishUtc.Kind == DateTimeKind.Utc &&
            CaptureUtc <= ReceiveUtc && ReceiveUtc <= PublishUtc;

        public static SensorTiming Now(double targetRateHz = 0.0, double effectiveRateHz = 0.0)
        {
            return Now(SystemTimeSource.Shared, targetRateHz, effectiveRateHz);
        }

        public static SensorTiming Now(
            ITimeSource timeSource,
            double targetRateHz = 0.0,
            double effectiveRateHz = 0.0)
        {
            ArgumentNullException.ThrowIfNull(timeSource);
            var now = timeSource.UtcNow;

            return new SensorTiming(
                CaptureUtc: now,
                ReceiveUtc: now,
                PublishUtc: now,
                CaptureAgeMs: 0.0,
                ReceiveToPublishMs: 0.0,
                TargetRateHz: targetRateHz,
                EffectiveRateHz: effectiveRateHz
            );
        }

        public static SensorTiming FromCapture(
            DateTime captureUtc,
            ITimeSource timeSource,
            double targetRateHz = 0.0,
            double effectiveRateHz = 0.0)
        {
            ArgumentNullException.ThrowIfNull(timeSource);
            var now = timeSource.UtcNow;
            return FromCapture(
                captureUtc: captureUtc,
                receiveUtc: now,
                publishUtc: now,
                targetRateHz: targetRateHz,
                effectiveRateHz: effectiveRateHz);
        }

        public static SensorTiming FromCapture(
            DateTime captureUtc,
            DateTime? receiveUtc = null,
            DateTime? publishUtc = null,
            double targetRateHz = 0.0,
            double effectiveRateHz = 0.0
        )
        {
            var receive = receiveUtc ?? DateTime.UtcNow;
            var publish = publishUtc ?? receive;
            var capture = captureUtc;

            return new SensorTiming(
                CaptureUtc: capture,
                ReceiveUtc: receive,
                PublishUtc: publish,
                CaptureAgeMs: Math.Max(0.0, (publish - capture).TotalMilliseconds),
                ReceiveToPublishMs: Math.Max(0.0, (publish - receive).TotalMilliseconds),
                TargetRateHz: targetRateHz,
                EffectiveRateHz: effectiveRateHz
            ).Sanitized();
        }

        public SensorTiming Sanitized()
        {
            // Missing or unordered evidence remains missing/unordered, never restamped.
            var receive = ReceiveUtc;
            var capture = CaptureUtc;
            var publish = PublishUtc;

            return new SensorTiming(
                CaptureUtc: capture,
                ReceiveUtc: receive,
                PublishUtc: publish,
                CaptureAgeMs: HasOrderedUtc ? (publish - capture).TotalMilliseconds : 0.0,
                ReceiveToPublishMs: HasOrderedUtc ? (publish - receive).TotalMilliseconds : 0.0,
                TargetRateHz: SafeNonNegative(TargetRateHz),
                EffectiveRateHz: SafeNonNegative(EffectiveRateHz)
            );
        }

        public double AgeMs(DateTime? utcNow = null)
        {
            var now = utcNow ?? DateTime.UtcNow;
            return Math.Max(0.0, (now - CaptureUtc).TotalMilliseconds);
        }

        private static double SafeNonNegative(double value)
        {
            if (!double.IsFinite(value))
                return 0.0;

            return value < 0.0 ? 0.0 : value;
        }
    }
}