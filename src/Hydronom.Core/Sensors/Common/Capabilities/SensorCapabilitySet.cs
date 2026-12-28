using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.Core.Sensors.Common.Capabilities
{
    /// <summary>
    /// SensÃ¶r runtime'Ä±n veya tek bir sensÃ¶rÃ¼n saÄŸladÄ±ÄŸÄ± capability listesi.
    /// </summary>
    public readonly record struct SensorCapabilitySet(
        IReadOnlyList<SensorCapability> Capabilities
    )
    {
        public static SensorCapabilitySet Empty => new(Array.Empty<SensorCapability>());

        public SensorCapabilitySet Sanitized()
        {
            if (Capabilities is null || Capabilities.Count == 0)
                return Empty;

            int count = Capabilities.Count;
            var result = new SensorCapability[count];
            int outLen = 0;

            for (int i = 0; i < count; i++)
            {
                var item = Capabilities[i].Sanitized();
                int existingIdx = -1;
                for (int j = 0; j < outLen; j++)
                {
                    if (string.Equals(result[j].Name, item.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        existingIdx = j;
                        break;
                    }
                }

                if (existingIdx < 0)
                {
                    result[outLen++] = item;
                }
                else if (item.Confidence > result[existingIdx].Confidence)
                {
                    result[existingIdx] = item;
                }
            }

            if (outLen != count)
                Array.Resize(ref result, outLen);

            return new SensorCapabilitySet(result);
        }

        public bool Has(string capabilityName, double minConfidence = 0.0)
        {
            if (string.IsNullOrWhiteSpace(capabilityName) || Capabilities is null || Capabilities.Count == 0)
                return false;

            var trimmed = capabilityName.Trim();
            for (int i = 0; i < Capabilities.Count; i++)
            {
                var c = Capabilities[i];
                if (c.Confidence >= minConfidence &&
                    string.Equals(c.Name?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public double GetConfidence(string capabilityName)
        {
            if (string.IsNullOrWhiteSpace(capabilityName) || Capabilities is null || Capabilities.Count == 0)
                return 0.0;

            var trimmed = capabilityName.Trim();
            double best = 0.0;
            bool found = false;
            for (int i = 0; i < Capabilities.Count; i++)
            {
                var c = Capabilities[i];
                if (string.Equals(c.Name?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    double conf = Math.Clamp(double.IsFinite(c.Confidence) ? c.Confidence : 0.0, 0.0, 1.0);
                    if (!found || conf > best)
                    {
                        best = conf;
                        found = true;
                    }
                }
            }

            return found ? best : 0.0;
        }

        public SensorCapabilitySet AddOrUpdate(SensorCapability capability)
        {
            var safe = Sanitized();
            var cap = capability.Sanitized();

            var list = safe.Capabilities
                .Where(x => !string.Equals(x.Name, cap.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();

            list.Add(cap);

            return new SensorCapabilitySet(list.ToArray()).Sanitized();
        }
    }
}

