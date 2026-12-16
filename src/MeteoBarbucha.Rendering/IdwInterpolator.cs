using System;

namespace MeteoBarbucha.Rendering
{
    /// <summary>
    /// Inverse-distance weighting helper using power p=2. Coordinates supplied by the
    /// caller must already use a consistent local metric (the map renderer scales longitude).
    /// </summary>
    internal static class IdwInterpolator
    {
        private const double ExactSampleDistanceSquared = 1e-12;

        internal static double Interpolate(
            double x,
            double y,
            double[] sampleX,
            double[] sampleY,
            double[] sampleValues,
            out double nearestValue)
        {
            if (sampleX == null) throw new ArgumentNullException(nameof(sampleX));
            if (sampleY == null) throw new ArgumentNullException(nameof(sampleY));
            if (sampleValues == null) throw new ArgumentNullException(nameof(sampleValues));
            if (sampleX.Length != sampleY.Length || sampleX.Length != sampleValues.Length)
                throw new ArgumentException("IDW sample coordinate/value arrays must have equal lengths.");
            if (sampleX.Length == 0)
                throw new ArgumentException("At least one IDW sample is required.");

            double weightedSum = 0.0;
            double weightSum = 0.0;
            double nearestDistanceSquared = double.MaxValue;
            nearestValue = sampleValues[0];

            for (int i = 0; i < sampleX.Length; i++)
            {
                double dx = x - sampleX[i];
                double dy = y - sampleY[i];
                double distanceSquared = dx * dx + dy * dy;

                if (distanceSquared < nearestDistanceSquared)
                {
                    nearestDistanceSquared = distanceSquared;
                    nearestValue = sampleValues[i];
                }

                if (distanceSquared <= ExactSampleDistanceSquared)
                    return sampleValues[i];

                // distanceSquared is already r². IDW with power p=2 is 1 / r²,
                // not 1 / (r²)² (which incorrectly applies p=4).
                double weight = 1.0 / distanceSquared;
                weightedSum += weight * sampleValues[i];
                weightSum += weight;
            }

            return weightSum > 0.0 ? weightedSum / weightSum : nearestValue;
        }
    }
}
