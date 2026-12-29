#if !UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Hribovc.AR.Location;

namespace Hribovc.AR.Location.Tests
{
    internal static class Program
    {
        private static int passed;
        private static int failed;

        private static int Main()
        {
            Run("Identical coordinates return 0 m", TestZeroDistance);
            Run("Double & float Haversine match known Maribor -> Triglav distance", TestMariborToTriglavDistance);
            Run("Antipodal coordinates do not return NaN", TestAntipodalDistanceNoNaN);
            Run("Bearing and Slovenian cardinal directions", TestBearingAndCardinals);
            Run("Distance formatting in meters and kilometers", TestFormatDistance);
            Run("Coordinate formatting works for all hemispheres (including lat <= 0)", TestFormatCoordinatesAllHemispheres);
            Run("MountainData.HasValidCoordinates filters invalid entries", TestCoordinateValidation);
            Run("Proximity ranking sorts closest mountain first for Maribor, Ljubljana, and Bovec", TestProximityRanking);
            Run("sample-mountains.json parses cleanly and has 5 valid Slovenian peaks", TestSampleMountainsJson);

            Console.WriteLine();
            Console.WriteLine($"Location tests finished: {passed} passed, {failed} failed.");
            return failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                passed++;
                Console.WriteLine($"  [PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"  [FAIL] {name}: {ex.Message}");
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void AssertInRange(double actual, double min, double max, string label)
        {
            Assert(actual >= min && actual <= max, $"{label}: expected [{min}, {max}], got {actual:F3}");
        }

        private static void TestZeroDistance()
        {
            double dist = GPSDistanceCalculator.CalculateDistanceMeters(46.5547, 15.6459, 46.5547, 15.6459);
            Assert(Math.Abs(dist) < 0.001, $"Expected 0 m, got {dist}");
        }

        private static void TestMariborToTriglavDistance()
        {
            var calc = new GPSDistanceCalculator();
            double mariborLat = 46.5547, mariborLon = 15.6459;
            double triglavLat = 46.3789, triglavLon = 13.8367;

            // Backwards-compatible (lat1, lat2, lon1, lon2) signature
            double doubleMeters = calc.CalculateDistance(mariborLat, triglavLat, mariborLon, triglavLon);
            float floatMeters = calc.CalculateDistance((float)mariborLat, (float)triglavLat, (float)mariborLon, (float)triglavLon);
            double staticMeters = GPSDistanceCalculator.CalculateDistanceMeters(mariborLat, mariborLon, triglavLat, triglavLon);

            // Air distance Maribor -> Triglav is ~140.1 km
            AssertInRange(doubleMeters / 1000.0, 139.0, 141.5, "Maribor -> Triglav (double km)");
            Assert(Math.Abs(doubleMeters - staticMeters) < 0.001, "Instance and static double methods must match");
            Assert(Math.Abs(doubleMeters - floatMeters) < 50.0, $"Float/double diff too large: {Math.Abs(doubleMeters - floatMeters)} m");
        }

        private static void TestAntipodalDistanceNoNaN()
        {
            double dist = GPSDistanceCalculator.CalculateDistanceMeters(0.0, 0.0, 0.0, 180.0);
            Assert(!double.IsNaN(dist) && !double.IsInfinity(dist), "Antipodal distance must be finite");
            AssertInRange(dist / 1000.0, 20000.0, 20030.0, "Half Earth circumference (km)");
        }

        private static void TestBearingAndCardinals()
        {
            Assert(GPSDistanceCalculator.BearingToCardinalSlovenian(0.0) == "S", "0° -> S (Sever)");
            Assert(GPSDistanceCalculator.BearingToCardinalSlovenian(90.0) == "V", "90° -> V (Vzhod)");
            Assert(GPSDistanceCalculator.BearingToCardinalSlovenian(180.0) == "J", "180° -> J (Jug)");
            Assert(GPSDistanceCalculator.BearingToCardinalSlovenian(270.0) == "Z", "270° -> Z (Zahod)");

            // Triglav is almost directly west of Maribor (~262°)
            double bearing = GPSDistanceCalculator.CalculateBearingDegrees(46.5547, 15.6459, 46.3789, 13.8367);
            AssertInRange(bearing, 255.0, 270.0, "Bearing Maribor -> Triglav");
            Assert(GPSDistanceCalculator.BearingToCardinalSlovenian(bearing) == "Z", "Maribor -> Triglav cardinal must be Z");
        }

        private static void TestFormatDistance()
        {
            Assert(GPSDistanceCalculator.FormatDistance(0) == "0 m", "0 m formatting");
            Assert(GPSDistanceCalculator.FormatDistance(450.4) == "450 m", "450 m formatting");
            Assert(GPSDistanceCalculator.FormatDistance(12400) == "12,4 km", $"Expected '12,4 km', got '{GPSDistanceCalculator.FormatDistance(12400)}'");
            Assert(GPSDistanceCalculator.FormatDistance(-5) == "N/A", "Negative distance returns N/A");
            Assert(GPSDistanceCalculator.FormatDistance(double.NaN) == "N/A", "NaN distance returns N/A");
        }

        private static void TestFormatCoordinatesAllHemispheres()
        {
            string maribor = GPSDistanceCalculator.FormatCoordinates(46.5547, 15.6459, 4);
            Assert(maribor.Contains("N") && maribor.Contains("E"), $"Expected N/E in '{maribor}'");

            string sydney = GPSDistanceCalculator.FormatCoordinates(-33.8688, 151.2093, 4);
            Assert(sydney.Contains("S") && sydney.Contains("E") && !sydney.Contains("-"), $"Expected S/E without minus in '{sydney}'");

            string quito = GPSDistanceCalculator.FormatCoordinates(0.0, -78.4678, 4);
            Assert(quito.Contains("N") && quito.Contains("W"), $"Expected N/W for equator/west in '{quito}'");
        }

        private static void TestCoordinateValidation()
        {
            var valid = new MountainData { id = "ok", name = "Triglav", latitude = 46.3789, longitude = 13.8367 };
            var badLat = new MountainData { id = "bad1", name = "BadLat", latitude = 95.0, longitude = 13.0 };
            var badNan = new MountainData { id = "bad2", name = "BadNaN", latitude = double.NaN, longitude = 13.0 };

            Assert(valid.HasValidCoordinates, "Valid mountain should pass");
            Assert(!badLat.HasValidCoordinates, "Latitude > 90 should fail");
            Assert(!badNan.HasValidCoordinates, "NaN latitude should fail");
        }

        private static void TestProximityRanking()
        {
            List<MountainData> peaks = LoadSamplePeaks();
            peaks.Add(new MountainData { id = "invalid", name = "Invalid", latitude = 999, longitude = 0 });

            // From Maribor -> Pohorje must be #1
            var fromMaribor = GPSDistanceCalculator.RankMountainsByDistance(46.5547, 15.6459, peaks);
            Assert(fromMaribor.Count == 5, $"Expected 5 valid peaks, got {fromMaribor.Count}");
            Assert(fromMaribor[0].Mountain.id == "pohorje", $"Expected Pohorje closest to Maribor, got {fromMaribor[0].Mountain.id}");
            for (int i = 1; i < fromMaribor.Count; i++)
            {
                Assert(fromMaribor[i - 1].DistanceMeters <= fromMaribor[i].DistanceMeters, "List must be sorted ascending");
            }

            // From Ljubljana -> Šmarna gora must be #1
            var fromLjubljana = GPSDistanceCalculator.RankMountainsByDistance(46.0569, 14.5058, peaks);
            Assert(fromLjubljana[0].Mountain.id == "smarna-gora", $"Expected Šmarna gora closest to Ljubljana, got {fromLjubljana[0].Mountain.id}");

            // From Bovec -> Mangart must be #1
            var fromBovec = GPSDistanceCalculator.RankMountainsByDistance(46.3378, 13.5522, peaks);
            Assert(fromBovec[0].Mountain.id == "mangart", $"Expected Mangart closest to Bovec, got {fromBovec[0].Mountain.id}");
        }

        private static void TestSampleMountainsJson()
        {
            List<MountainData> peaks = LoadSamplePeaks();
            Assert(peaks.Count == 5, $"Expected 5 mountains in sample-mountains.json, got {peaks.Count}");
            foreach (MountainData peak in peaks)
            {
                Assert(!string.IsNullOrWhiteSpace(peak.id), "Mountain id missing");
                Assert(!string.IsNullOrWhiteSpace(peak.name), "Mountain name missing");
                Assert(!string.IsNullOrWhiteSpace(peak.modelPrefabId), "modelPrefabId missing");
                Assert(peak.elevationMeters > 0, $"Invalid elevation for {peak.name}");
                Assert(peak.HasValidCoordinates, $"Invalid coordinates for {peak.name}");
            }
        }

        private static List<MountainData> LoadSamplePeaks()
        {
            string jsonPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Data", "sample-mountains.json"));
            Assert(File.Exists(jsonPath), $"sample-mountains.json not found at {jsonPath}");

            string raw = File.ReadAllText(jsonPath);
            using JsonDocument doc = JsonDocument.Parse(raw);
            var list = new List<MountainData>();

            foreach (JsonElement el in doc.RootElement.GetProperty("mountains").EnumerateArray())
            {
                list.Add(new MountainData
                {
                    id = el.GetProperty("id").GetString(),
                    name = el.GetProperty("name").GetString(),
                    region = el.GetProperty("region").GetString(),
                    elevationMeters = el.GetProperty("elevationMeters").GetInt32(),
                    latitude = el.GetProperty("latitude").GetDouble(),
                    longitude = el.GetProperty("longitude").GetDouble(),
                    description = el.GetProperty("description").GetString(),
                    modelPrefabId = el.GetProperty("modelPrefabId").GetString()
                });
            }

            return list;
        }
    }
}
#endif
