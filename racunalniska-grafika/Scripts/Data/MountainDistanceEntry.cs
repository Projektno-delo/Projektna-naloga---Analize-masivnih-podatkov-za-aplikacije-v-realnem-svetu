using System;

namespace Hribovc.AR.Location
{
    /// <summary>
    /// Pairing of a mountain entity with its computed air distance and bearing
    /// from the user's current GPS position.
    /// </summary>
    public sealed class MountainDistanceEntry : IComparable<MountainDistanceEntry>
    {
        public MountainData Mountain { get; }
        public double DistanceMeters { get; }
        public double DistanceKilometers => DistanceMeters / 1000.0;
        public string FormattedDistance { get; }
        public double BearingDegrees { get; }
        public string CardinalDirection { get; }

        public MountainDistanceEntry(
            MountainData mountain,
            double distanceMeters,
            string formattedDistance,
            double bearingDegrees,
            string cardinalDirection)
        {
            Mountain = mountain ?? throw new ArgumentNullException(nameof(mountain));
            DistanceMeters = distanceMeters;
            FormattedDistance = formattedDistance ?? string.Empty;
            BearingDegrees = bearingDegrees;
            CardinalDirection = cardinalDirection ?? string.Empty;
        }

        public int CompareTo(MountainDistanceEntry other)
        {
            if (other == null)
            {
                return -1;
            }

            int distanceComparison = DistanceMeters.CompareTo(other.DistanceMeters);
            if (distanceComparison != 0)
            {
                return distanceComparison;
            }

            return string.Compare(Mountain.name, other.Mountain.name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
