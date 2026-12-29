using System;
using System.Collections.Generic;
using UnityEngine;

namespace Hribovc.AR.Location
{
    /// <summary>
    /// Coordinates the mountain list and the GPS service: computes air distance
    /// from the user's current position to every peak, sorts mountains by proximity,
    /// tracks the selected peak, and notifies the AR UI via events.
    /// </summary>
    public class PrepareData : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("Optional GPS reference. Falls back to GPS.Instance if left unassigned.")]
        [SerializeField] private GPS gpsService = null;

        [Tooltip("Component implementing IMountainDataProvider (e.g. LoadFromData or SampleMountainDataProvider).")]
        [SerializeField] private MonoBehaviour dataProviderComponent = null;

        [Header("Behavior")]
        [SerializeField] private bool autoSelectNearest = true;
        [SerializeField] private bool logRankingToConsole = false;

        private readonly List<MountainData> allMountains = new List<MountainData>();
        private readonly List<MountainDistanceEntry> sortedMountains = new List<MountainDistanceEntry>();

        private IMountainDataProvider dataProvider;
        private GPS subscribedGps;
        private string selectedMountainId;

        public IReadOnlyList<MountainData> AllMountains => allMountains;
        public IReadOnlyList<MountainDistanceEntry> SortedMountains => sortedMountains;
        public MountainDistanceEntry SelectedMountain { get; private set; }
        public bool HasRankedMountains => sortedMountains.Count > 0;

        public event Action<IReadOnlyList<MountainDistanceEntry>> OnMountainsRanked;
        public event Action<MountainDistanceEntry> OnSelectedMountainChanged;

        private void Awake()
        {
            ResolveDataProvider();
        }

        private void OnEnable()
        {
            SubscribeToDataProvider();
            SubscribeToGps();
        }

        private void Start()
        {
            // GPS.Instance is guaranteed to be initialized by Start()
            if (subscribedGps == null)
            {
                SubscribeToGps();
            }

            if (dataProvider != null && dataProvider.IsLoaded)
            {
                SetMountains(dataProvider.Mountains);
            }
            else if (dataProvider != null)
            {
                dataProvider.LoadMountains();
            }

            if (allMountains.Count > 0 && subscribedGps != null && subscribedGps.HasValidLocation)
            {
                RecalculateDistances(subscribedGps.latitude, subscribedGps.longitude);
            }
        }

        private void OnDisable()
        {
            UnsubscribeFromDataProvider();
            UnsubscribeFromGps();
        }

        /// <summary>
        /// Attaches a mountain data provider at runtime (for example, Gašper's LoadFromData).
        /// </summary>
        public void SetDataProvider(IMountainDataProvider provider)
        {
            UnsubscribeFromDataProvider();
            dataProvider = provider;
            SubscribeToDataProvider();

            if (dataProvider != null)
            {
                if (dataProvider.IsLoaded)
                {
                    SetMountains(dataProvider.Mountains);
                }
                else
                {
                    dataProvider.LoadMountains();
                }
            }
        }

        /// <summary>
        /// Replaces the active mountain catalogue and immediately recalculates distances
        /// if a valid GPS fix is already available.
        /// </summary>
        public void SetMountains(IEnumerable<MountainData> mountains)
        {
            allMountains.Clear();
            if (mountains != null)
            {
                foreach (MountainData mountain in mountains)
                {
                    if (mountain != null && mountain.HasValidCoordinates)
                    {
                        allMountains.Add(mountain);
                    }
                }
            }

            RecalculateDistances();
        }

        /// <summary>
        /// Recalculates distance and proximity order using the latest coordinates from GPS.
        /// </summary>
        public void RecalculateDistances()
        {
            GPS activeGps = GetActiveGps();
            if (activeGps == null || !activeGps.HasValidLocation)
            {
                return;
            }

            RecalculateDistances(activeGps.latitude, activeGps.longitude);
        }

        /// <summary>
        /// Recalculates distance and proximity order for explicit user coordinates.
        /// </summary>
        public void RecalculateDistances(double userLatitude, double userLongitude)
        {
            List<MountainDistanceEntry> ranked =
                GPSDistanceCalculator.RankMountainsByDistance(userLatitude, userLongitude, allMountains);

            sortedMountains.Clear();
            sortedMountains.AddRange(ranked);

            if (logRankingToConsole)
            {
                LogRankedMountains(userLatitude, userLongitude);
            }

            OnMountainsRanked?.Invoke(sortedMountains);
            RefreshSelectedMountain();
        }

        /// <summary>
        /// Returns up to <paramref name="count"/> closest mountains from the current GPS location.
        /// </summary>
        public List<MountainDistanceEntry> GetNearestMountains(int count)
        {
            var result = new List<MountainDistanceEntry>();
            if (count <= 0 || sortedMountains.Count == 0)
            {
                return result;
            }

            int limit = Math.Min(count, sortedMountains.Count);
            for (int i = 0; i < limit; i++)
            {
                result.Add(sortedMountains[i]);
            }

            return result;
        }

        /// <summary>
        /// Finds a ranked mountain entry by its unique ID.
        /// </summary>
        public MountainDistanceEntry GetMountainEntryById(string mountainId)
        {
            if (string.IsNullOrWhiteSpace(mountainId))
            {
                return null;
            }

            foreach (MountainDistanceEntry entry in sortedMountains)
            {
                if (string.Equals(entry.Mountain.id, mountainId, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }

            return null;
        }

        /// <summary>
        /// Selects a mountain by ID so AR UI and UpdateGPSLocation track its live distance.
        /// </summary>
        public bool SelectMountain(string mountainId)
        {
            if (string.IsNullOrWhiteSpace(mountainId))
            {
                return false;
            }

            MountainDistanceEntry entry = GetMountainEntryById(mountainId);
            if (entry != null)
            {
                selectedMountainId = entry.Mountain.id;
                SelectedMountain = entry;
                OnSelectedMountainChanged?.Invoke(SelectedMountain);
                return true;
            }

            // Remember the requested ID even if GPS fix has not arrived yet
            foreach (MountainData mountain in allMountains)
            {
                if (string.Equals(mountain.id, mountainId, StringComparison.OrdinalIgnoreCase))
                {
                    selectedMountainId = mountain.id;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Selects the closest peak in the current ranked list.
        /// </summary>
        public bool SelectNearestMountain()
        {
            if (sortedMountains.Count == 0)
            {
                return false;
            }

            return SelectMountain(sortedMountains[0].Mountain.id);
        }

        /// <summary>
        /// Cycles selection to the next mountain in proximity order.
        /// </summary>
        public bool SelectNextMountain()
        {
            return CycleSelection(1);
        }

        /// <summary>
        /// Cycles selection to the previous mountain in proximity order.
        /// </summary>
        public bool SelectPreviousMountain()
        {
            return CycleSelection(-1);
        }

        private bool CycleSelection(int delta)
        {
            if (sortedMountains.Count == 0)
            {
                return false;
            }

            int currentIndex = -1;
            if (!string.IsNullOrEmpty(selectedMountainId))
            {
                for (int i = 0; i < sortedMountains.Count; i++)
                {
                    if (string.Equals(sortedMountains[i].Mountain.id, selectedMountainId, StringComparison.OrdinalIgnoreCase))
                    {
                        currentIndex = i;
                        break;
                    }
                }
            }

            int nextIndex = currentIndex < 0
                ? 0
                : (currentIndex + delta + sortedMountains.Count) % sortedMountains.Count;

            return SelectMountain(sortedMountains[nextIndex].Mountain.id);
        }

        private void RefreshSelectedMountain()
        {
            if (sortedMountains.Count == 0)
            {
                if (SelectedMountain != null)
                {
                    SelectedMountain = null;
                    OnSelectedMountainChanged?.Invoke(null);
                }

                return;
            }

            MountainDistanceEntry resolved = null;
            if (!string.IsNullOrEmpty(selectedMountainId))
            {
                resolved = GetMountainEntryById(selectedMountainId);
            }

            if (resolved == null && autoSelectNearest)
            {
                resolved = sortedMountains[0];
                selectedMountainId = resolved.Mountain.id;
            }

            SelectedMountain = resolved;
            OnSelectedMountainChanged?.Invoke(SelectedMountain);
        }

        private void ResolveDataProvider()
        {
            if (dataProviderComponent != null)
            {
                dataProvider = dataProviderComponent as IMountainDataProvider;
                if (dataProvider == null)
                {
                    Debug.LogWarning(
                        $"[PrepareData] Dodeljena komponenta '{dataProviderComponent.name}' ne implementira IMountainDataProvider."
                    );
                }
            }

            if (dataProvider == null)
            {
                dataProvider = GetComponent<IMountainDataProvider>();
            }
        }

        private GPS GetActiveGps()
        {
            if (gpsService != null)
            {
                return gpsService;
            }

            if (GPS.Instance != null)
            {
                return GPS.Instance;
            }

#if UNITY_2023_1_OR_NEWER
            return FindAnyObjectByType<GPS>();
#else
            return FindObjectOfType<GPS>();
#endif
        }

        private void SubscribeToDataProvider()
        {
            if (dataProvider != null)
            {
                dataProvider.OnMountainsLoaded -= HandleMountainsLoaded;
                dataProvider.OnMountainsLoaded += HandleMountainsLoaded;
            }
        }

        private void UnsubscribeFromDataProvider()
        {
            if (dataProvider != null)
            {
                dataProvider.OnMountainsLoaded -= HandleMountainsLoaded;
            }
        }

        private void SubscribeToGps()
        {
            GPS active = GetActiveGps();
            if (active == null || subscribedGps == active)
            {
                return;
            }

            UnsubscribeFromGps();
            subscribedGps = active;
            subscribedGps.OnLocationUpdated += HandleLocationUpdated;
        }

        private void UnsubscribeFromGps()
        {
            if (subscribedGps != null)
            {
                subscribedGps.OnLocationUpdated -= HandleLocationUpdated;
                subscribedGps = null;
            }
        }

        private void HandleMountainsLoaded(IReadOnlyList<MountainData> loadedMountains)
        {
            SetMountains(loadedMountains);
        }

        private void HandleLocationUpdated(double lat, double lon)
        {
            RecalculateDistances(lat, lon);
        }

        private void LogRankedMountains(double userLat, double userLon)
        {
            Debug.Log($"[PrepareData] Gore razvrščene glede na ({userLat:F5}, {userLon:F5}):");
            for (int i = 0; i < sortedMountains.Count; i++)
            {
                MountainDistanceEntry entry = sortedMountains[i];
                Debug.Log(
                    $"  {i + 1}. {entry.Mountain.name} ({entry.Mountain.elevationMeters} m) — " +
                    $"{entry.FormattedDistance} ({entry.CardinalDirection})"
                );
            }
        }
    }
}
