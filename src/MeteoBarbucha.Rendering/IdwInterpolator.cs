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

        private readonly struct Neighbor
        {
            public double DistanceSquared { get; }
            public double Value { get; }

            public Neighbor(double distanceSquared, double value)
            {
                DistanceSquared = distanceSquared;
                Value = value;
            }
        }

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
            var nearest = new List<Neighbor>(_neighborCount);
            Search(_root, x, y, nearest);

            if (nearest.Count == 0)
                throw new InvalidOperationException("The IDW spatial index contains no samples.");

            nearestValue = nearest[0].Value;
            double weightedSum = 0.0;
            double weightSum = 0.0;

            for (int i = 0; i < nearest.Count; i++)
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

        private void Search(Node node, double x, double y, List<Neighbor> nearest)
        {
            if (node == null) return;

            double dx = x - node.Sample.X;
            double dy = y - node.Sample.Y;
            double distanceSquared = dx * dx + dy * dy;
            AddNeighbor(nearest, new Neighbor(distanceSquared, node.Sample.Value));

            double splitDelta = node.Axis == 0 ? dx : dy;
            Node near = splitDelta <= 0.0 ? node.Left : node.Right;
            Node far = splitDelta <= 0.0 ? node.Right : node.Left;

            Search(near, x, y, nearest);

            double worstDistanceSquared = nearest.Count < _neighborCount
                ? double.PositiveInfinity
                : nearest[nearest.Count - 1].DistanceSquared;

            if (splitDelta * splitDelta <= worstDistanceSquared)
                Search(far, x, y, nearest);
        }

        private void AddNeighbor(List<Neighbor> nearest, Neighbor candidate)
        {
            int insertAt = nearest.Count;
            while (insertAt > 0 && nearest[insertAt - 1].DistanceSquared > candidate.DistanceSquared)
                insertAt--;

            if (insertAt >= _neighborCount)
                return;

            nearest.Insert(insertAt, candidate);
            if (nearest.Count > _neighborCount)
                nearest.RemoveAt(nearest.Count - 1);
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
