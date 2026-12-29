using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Hribovc.AR.Location
{
    /// <summary>
    /// Central Haversine distance, bearing, formatting, and proximity-ranking helper
    /// for the Hribovc AR module.
    /// </summary>
    public class GPSDistanceCalculator : MonoBehaviour
    {
        public const double EarthRadiusKm = 6371.0088;
        public const double EarthRadiusMeters = EarthRadiusKm * 1000.0;

        private static readonly string[] SlovenianCardinals =
            { "S", "SV", "V", "JV", "J", "JZ", "Z", "SZ" };

        private static readonly CultureInfo SlovenianCulture = new CultureInfo("sl-SI");

        /// <summary>
        /// Backwards-compatible signature from the starter script.
        /// Parameter order: (lat1, lat2, lon1, lon2). Returns air distance in meters.
        /// </summary>
        public float CalculateDistance(float lat_1, float lat_2, float long_1, float long_2)
        {
            return (float)CalculateDistance((double)lat_1, (double)lat_2, (double)long_1, (double)long_2);
        }

        /// <summary>
        /// Double-precision overload aligned with GPS.cs (double latitude/longitude).
        /// Parameter order matches CalculateDistance(float): (lat1, lat2, lon1, lon2).
        /// Returns air distance in meters.
        /// </summary>
        public double CalculateDistance(double lat1, double lat2, double lon1, double lon2)
        {
            return CalculateDistanceMeters(lat1, lon1, lat2, lon2);
        }

        /// <summary>
        /// Calculates great-circle (Haversine) distance in meters between two WGS84 points.
        /// Parameter order: (lat1, lon1, lat2, lon2).
        /// </summary>
        public static double CalculateDistanceMeters(double lat1, double lon1, double lat2, double lon2)
        {
            double lat1Rad = DegreesToRadians(lat1);
            double lat2Rad = DegreesToRadians(lat2);
            double dLatRad = DegreesToRadians(lat2 - lat1);
            double dLonRad = DegreesToRadians(lon2 - lon1);

            double sinHalfLat = Math.Sin(dLatRad / 2.0);
            double sinHalfLon = Math.Sin(dLonRad / 2.0);

            double a = (sinHalfLat * sinHalfLat) +
                       (Math.Cos(lat1Rad) * Math.Cos(lat2Rad) * sinHalfLon * sinHalfLon);

            // Clamp against floating-point drift slightly outside [0, 1]
            a = Math.Max(0.0, Math.Min(1.0, a));

            double c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a));
            return EarthRadiusMeters * c;
        }

        /// <summary>
        /// Calculates great-circle (Haversine) distance in kilometers.
        /// </summary>
        public static double CalculateDistanceKilometers(double lat1, double lon1, double lat2, double lon2)
        {
            return CalculateDistanceMeters(lat1, lon1, lat2, lon2) / 1000.0;
        }

        /// <summary>
        /// Calculates initial compass bearing in degrees [0, 360) from source to target point.
        /// </summary>
        public static double CalculateBearingDegrees(double fromLat, double fromLon, double toLat, double toLon)
        {
            double lat1Rad = DegreesToRadians(fromLat);
            double lat2Rad = DegreesToRadians(toLat);
            double dLonRad = DegreesToRadians(toLon - fromLon);

            double y = Math.Sin(dLonRad) * Math.Cos(lat2Rad);
            double x = (Math.Cos(lat1Rad) * Math.Sin(lat2Rad)) -
                       (Math.Sin(lat1Rad) * Math.Cos(lat2Rad) * Math.Cos(dLonRad));

            double bearingRad = Math.Atan2(y, x);
            double bearingDeg = RadiansToDegrees(bearingRad);
            return (bearingDeg + 360.0) % 360.0;
        }

        /// <summary>
        /// Converts a compass bearing in degrees [0, 360) to a Slovenian 8-point cardinal label.
        /// </summary>
        public static string BearingToCardinalSlovenian(double bearingDegrees)
        {
            double normalized = ((bearingDegrees % 360.0) + 360.0) % 360.0;
            int index = (int)Math.Round(normalized / 45.0) % 8;
            return SlovenianCardinals[index];
        }

        /// <summary>
        /// Formats distance in meters as human-readable meters (&lt; 1 km) or kilometers (&gt;= 1 km).
        /// </summary>
        public static string FormatDistance(double distanceMeters)
        {
            if (double.IsNaN(distanceMeters) || double.IsInfinity(distanceMeters) || distanceMeters < 0.0)
            {
                return "N/A";
            }

            if (distanceMeters < 1000.0)
            {
                return $"{Math.Round(distanceMeters):0} m";
            }

            double km = distanceMeters / 1000.0;
            return string.Format(SlovenianCulture, "{0:0.0} km", km);
        }

        /// <summary>
        /// Formats WGS84 coordinates cleanly for any hemisphere (positive or negative lat/lon).
        /// </summary>
        public static string FormatCoordinates(double latitude, double longitude, int decimals = 5)
        {
            string format = "F" + Math.Max(0, decimals);
            string latHemisphere = latitude >= 0.0 ? "N" : "S";
            string lonHemisphere = longitude >= 0.0 ? "E" : "W";

            string latText = Math.Abs(latitude).ToString(format, SlovenianCulture);
            string lonText = Math.Abs(longitude).ToString(format, SlovenianCulture);
            return $"{latText}° {latHemisphere}, {lonText}° {lonHemisphere}";
        }

        /// <summary>
        /// Computes distance and bearing from the user's position to every valid mountain
        /// and returns a list sorted ascending by proximity.
        /// </summary>
        public static List<MountainDistanceEntry> RankMountainsByDistance(
            double userLatitude,
            double userLongitude,
            IEnumerable<MountainData> mountains)
        {
            var ranked = new List<MountainDistanceEntry>();
            if (mountains == null)
            {
                return ranked;
            }

            foreach (MountainData mountain in mountains)
            {
                if (mountain == null || !mountain.HasValidCoordinates)
                {
                    continue;
                }

                double meters = CalculateDistanceMeters(
                    userLatitude,
                    userLongitude,
                    mountain.latitude,
                    mountain.longitude
                );
                double bearing = CalculateBearingDegrees(
                    userLatitude,
                    userLongitude,
                    mountain.latitude,
                    mountain.longitude
                );

                ranked.Add(new MountainDistanceEntry(
                    mountain,
                    meters,
                    FormatDistance(meters),
                    bearing,
                    BearingToCardinalSlovenian(bearing)
                ));
            }

            ranked.Sort();
            return ranked;
        }

        private static double DegreesToRadians(double degrees) => degrees * (Math.PI / 180.0);

        private static double RadiansToDegrees(double radians) => radians * (180.0 / Math.PI);
    }
}
