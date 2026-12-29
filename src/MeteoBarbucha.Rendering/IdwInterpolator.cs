using System;
using System.Collections.Generic;

namespace MeteoBarbucha.Rendering
{
    /// <summary>
    /// Local inverse-distance weighting (power p=2) backed by a balanced 2D KD-tree.
    /// The index is built once per raster and each pixel queries only the nearest samples,
    /// avoiding a full scan of every grid point for every output pixel.
    /// </summary>
    internal sealed class IdwInterpolator
    {
        private const double ExactSampleDistanceSquared = 1e-12;
        internal const int DefaultNeighborCount = 16;

        private readonly int _neighborCount;
        private readonly Node _root;

        private sealed class Sample
        {
            public double X;
            public double Y;
            public double Value;
        }

        private sealed class Node
        {
            public Sample Sample;
            public int Axis;
            public Node Left;
            public Node Right;
        }

        internal readonly struct Neighbor
        {
            public double DistanceSquared { get; }
            public double Value { get; }

            public Neighbor(double distanceSquared, double value)
            {
                DistanceSquared = distanceSquared;
                Value = value;
            }
        }

        internal Neighbor[] CreateScratchBuffer() => new Neighbor[_neighborCount];

        internal IdwInterpolator(
            double[] sampleX,
            double[] sampleY,
            double[] sampleValues,
            int neighborCount = DefaultNeighborCount)
        {
            if (sampleX == null) throw new ArgumentNullException(nameof(sampleX));
            if (sampleY == null) throw new ArgumentNullException(nameof(sampleY));
            if (sampleValues == null) throw new ArgumentNullException(nameof(sampleValues));
            if (sampleX.Length != sampleY.Length || sampleX.Length != sampleValues.Length)
                throw new ArgumentException("IDW sample coordinate/value arrays must have equal lengths.");
            if (sampleX.Length == 0)
                throw new ArgumentException("At least one IDW sample is required.");
            if (neighborCount < 1)
                throw new ArgumentOutOfRangeException(nameof(neighborCount));

            _neighborCount = Math.Min(neighborCount, sampleX.Length);
            var samples = new Sample[sampleX.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                if (double.IsNaN(sampleX[i]) || double.IsInfinity(sampleX[i]) ||
                    double.IsNaN(sampleY[i]) || double.IsInfinity(sampleY[i]) ||
                    double.IsNaN(sampleValues[i]) || double.IsInfinity(sampleValues[i]))
                {
                    throw new ArgumentException("IDW samples must contain only finite coordinates and values.");
                }

                samples[i] = new Sample
                {
                    X = sampleX[i],
                    Y = sampleY[i],
                    Value = sampleValues[i]
                };
            }

            _root = Build(samples, 0, samples.Length, 0);
        }

        private static Node Build(Sample[] samples, int start, int length, int axis)
        {
            if (length <= 0) return null;

            Array.Sort(samples, start, length, Comparer<Sample>.Create((a, b) =>
                axis == 0 ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y)));

            int middle = start + length / 2;
            var node = new Node { Sample = samples[middle], Axis = axis };
            int nextAxis = 1 - axis;
            node.Left = Build(samples, start, middle - start, nextAxis);
            node.Right = Build(samples, middle + 1, start + length - middle - 1, nextAxis);
            return node;
        }

        internal double Interpolate(double x, double y, out double nearestValue)
        {
            return Interpolate(x, y, CreateScratchBuffer(), out nearestValue);
        }

        internal double Interpolate(double x, double y, Neighbor[] nearest, out double nearestValue)
        {
            if (nearest == null || nearest.Length < _neighborCount)
                throw new ArgumentException("IDW scratch buffer must have at least neighborCount elements.", nameof(nearest));

            int count = 0;
            Search(_root, x, y, nearest, ref count);

            if (count == 0)
                throw new InvalidOperationException("The IDW spatial index contains no samples.");

            nearestValue = nearest[0].Value;
            double weightedSum = 0.0;
            double weightSum = 0.0;

            for (int i = 0; i < count; i++)
            {
                var sample = nearest[i];
                if (sample.DistanceSquared <= ExactSampleDistanceSquared)
                    return sample.Value;

                // distanceSquared is already r². IDW with power p=2 is 1 / r²,
                // not 1 / (r²)² (which incorrectly applies p=4).
                double weight = 1.0 / sample.DistanceSquared;
                weightedSum += weight * sample.Value;
                weightSum += weight;
            }

            return weightSum > 0.0 ? weightedSum / weightSum : nearestValue;
        }

        /// <summary>
        /// Smoothly blends categorical colors (e.g. Significant Weather WMO codes) using softened
        /// inverse-distance weights in RGB space — produces organic, soft transitions between
        /// weather zones without inventing invalid intermediate WMO codes.
        /// </summary>
        internal void InterpolateBlendedColor(
            double x,
            double y,
            Neighbor[] nearest,
            Func<double, (byte R, byte G, byte B)> colorLookup,
            double softeningDistSq,
            out float rOut,
            out float gOut,
            out float bOut)
        {
            int count = 0;
            Search(_root, x, y, nearest, ref count);
            if (count == 0)
            {
                rOut = gOut = bOut = 200f;
                return;
            }

            double rSum = 0.0, gSum = 0.0, bSum = 0.0, wSum = 0.0;
            for (int i = 0; i < count; i++)
            {
                var sample = nearest[i];
                double w = 1.0 / (sample.DistanceSquared + softeningDistSq);
                var (cr, cg, cb) = colorLookup(sample.Value);
                rSum += w * cr;
                gSum += w * cg;
                bSum += w * cb;
                wSum += w;
            }

            if (wSum > 0.0)
            {
                rOut = (float)(rSum / wSum);
                gOut = (float)(gSum / wSum);
                bOut = (float)(bSum / wSum);
            }
            else
            {
                var (cr, cg, cb) = colorLookup(nearest[0].Value);
                rOut = cr; gOut = cg; bOut = cb;
            }
        }

        private void Search(Node node, double x, double y, Neighbor[] nearest, ref int count)
        {
            if (node == null) return;

            double dx = x - node.Sample.X;
            double dy = y - node.Sample.Y;
            double distanceSquared = dx * dx + dy * dy;
            AddNeighbor(nearest, ref count, new Neighbor(distanceSquared, node.Sample.Value));

            double splitDelta = node.Axis == 0 ? dx : dy;
            Node near = splitDelta <= 0.0 ? node.Left : node.Right;
            Node far = splitDelta <= 0.0 ? node.Right : node.Left;

            Search(near, x, y, nearest, ref count);

            double worstDistanceSquared = count < _neighborCount
                ? double.PositiveInfinity
                : nearest[count - 1].DistanceSquared;

            if (splitDelta * splitDelta <= worstDistanceSquared)
                Search(far, x, y, nearest, ref count);
        }

        private void AddNeighbor(Neighbor[] nearest, ref int count, Neighbor candidate)
        {
            if (count == _neighborCount && candidate.DistanceSquared >= nearest[count - 1].DistanceSquared)
                return;

            int insertAt = count < _neighborCount ? count : _neighborCount - 1;
            if (count < _neighborCount)
                count++;

            while (insertAt > 0 && nearest[insertAt - 1].DistanceSquared > candidate.DistanceSquared)
            {
                nearest[insertAt] = nearest[insertAt - 1];
                insertAt--;
            }

            nearest[insertAt] = candidate;
        }

        // Retained as a convenience for small deterministic tests and call sites.
        internal static double Interpolate(
            double x,
            double y,
            double[] sampleX,
            double[] sampleY,
            double[] sampleValues,
            out double nearestValue)
        {
            return new IdwInterpolator(sampleX, sampleY, sampleValues)
                .Interpolate(x, y, out nearestValue);
        }
    }
}
