using System;
using UnityEngine;
using UnityEngine.UI;

namespace Hribovc.AR.Location
{
    /// <summary>
    /// Formats and updates the AR overlay with live GPS coordinates, GPS status feedback,
    /// and real-time air distance (m / km) to the currently displayed mountain.
    /// Removes the starter script's lat &gt; 0.0 restriction so all valid coordinates work.
    /// </summary>
    public class UpdateGPSLocation : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("Optional GPS reference. Falls back to GPS.Instance if left unassigned.")]
        [SerializeField] private GPS gpsService = null;

        [Tooltip("Optional PrepareData reference for automatically tracking the selected peak.")]
        [SerializeField] private PrepareData prepareData = null;

        [Header("UI Targets (UnityEngine.UI.Text)")]
        // Preserved field name from the starter script for compatibility
        public Text GPSCoordinates;

        [Tooltip("Optional text element for GPS status / permission messages.")]
        [SerializeField] private Text gpsStatusText = null;

        [Tooltip("Optional text element for the selected mountain name, elevation, and region.")]
        [SerializeField] private Text mountainInfoText = null;

        [Tooltip("Optional text element for the live air distance to the displayed mountain (m / km).")]
        [SerializeField] private Text distanceText = null;

        [Header("Formatting")]
        [SerializeField, Range(2, 6)] private int coordinateDecimals = 5;
        [SerializeField] private bool includeAccuracyMeters = true;
        [SerializeField] private bool includeCardinalDirection = true;

        private GPS subscribedGps;
        private PrepareData subscribedPrepareData;
        private MountainData manualTargetMountain;

        public string FormattedCoordinates { get; private set; } = string.Empty;
        public string FormattedStatus { get; private set; } = string.Empty;
        public string FormattedMountainInfo { get; private set; } = string.Empty;
        public string FormattedDistance { get; private set; } = string.Empty;

        /// <summary>
        /// Fired whenever any overlay text changes (useful if AR UI uses TextMeshPro or UI Toolkit).
        /// Parameters: (coordinates, status, mountainInfo, distance).
        /// </summary>
        public event Action<string, string, string, string> OnOverlayUpdated;

        private void OnEnable()
        {
            Subscribe();
            RefreshOverlay();
        }

        private void Start()
        {
            // Ensure late-initialized GPS.Instance is bound
            Subscribe();
            RefreshOverlay();
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        /// <summary>
        /// Overrides the displayed mountain directly (for example when placing a specific 3D prefab in AR).
        /// Pass null to follow PrepareData.SelectedMountain again.
        /// </summary>
        public void SetTargetMountain(MountainData mountain)
        {
            manualTargetMountain = mountain;
            RefreshOverlay();
        }

        /// <summary>
        /// Recomputes formatted coordinates, status, and live mountain distance and pushes them to UI targets.
        /// </summary>
        public void RefreshOverlay()
        {
            GPS activeGps = GetActiveGps();

            if (activeGps == null)
            {
                FormattedStatus = "GPS storitev ni inicializirana.";
                FormattedCoordinates = FormattedStatus;
                UpdateMountainTexts(null, null);
                ApplyToUi();
                return;
            }

            FormattedStatus = activeGps.StatusMessage;

            if (activeGps.HasValidLocation)
            {
                string coords = GPSDistanceCalculator.FormatCoordinates(
                    activeGps.latitude,
                    activeGps.longitude,
                    coordinateDecimals
                );

                if (includeAccuracyMeters && activeGps.horizontalAccuracy > 0f)
                {
                    FormattedCoordinates = $"{coords} (±{Mathf.RoundToInt(activeGps.horizontalAccuracy)} m)";
                }
                else
                {
                    FormattedCoordinates = coords;
                }
            }
            else
            {
                FormattedCoordinates = activeGps.StatusMessage;
            }

            MountainDistanceEntry trackedEntry = ResolveDisplayedMountainEntry(activeGps);
            MountainData trackedMountain = trackedEntry != null
                ? trackedEntry.Mountain
                : manualTargetMountain;

            UpdateMountainTexts(trackedMountain, trackedEntry);
            ApplyToUi();
        }

        private MountainDistanceEntry ResolveDisplayedMountainEntry(GPS activeGps)
        {
            if (manualTargetMountain != null)
            {
                if (activeGps != null && activeGps.HasValidLocation && manualTargetMountain.HasValidCoordinates)
                {
                    double meters = GPSDistanceCalculator.CalculateDistanceMeters(
                        activeGps.latitude,
                        activeGps.longitude,
                        manualTargetMountain.latitude,
                        manualTargetMountain.longitude
                    );
                    double bearing = GPSDistanceCalculator.CalculateBearingDegrees(
                        activeGps.latitude,
                        activeGps.longitude,
                        manualTargetMountain.latitude,
                        manualTargetMountain.longitude
                    );

                    return new MountainDistanceEntry(
                        manualTargetMountain,
                        meters,
                        GPSDistanceCalculator.FormatDistance(meters),
                        bearing,
                        GPSDistanceCalculator.BearingToCardinalSlovenian(bearing)
                    );
                }

                return null;
            }

            PrepareData activePrepareData = GetActivePrepareData();
            return activePrepareData != null ? activePrepareData.SelectedMountain : null;
        }

        private void UpdateMountainTexts(MountainData mountain, MountainDistanceEntry entry)
        {
            if (mountain == null)
            {
                FormattedMountainInfo = "Izberi goro za prikaz podatkov.";
                FormattedDistance = string.Empty;
                return;
            }

            string regionPart = string.IsNullOrWhiteSpace(mountain.region)
                ? string.Empty
                : $" · {mountain.region}";

            FormattedMountainInfo = $"{mountain.name} ({mountain.elevationMeters} m){regionPart}";

            if (entry == null)
            {
                FormattedDistance = "Razdalja: čakanje na GPS ...";
            }
            else if (includeCardinalDirection && !string.IsNullOrEmpty(entry.CardinalDirection))
            {
                FormattedDistance = $"{entry.FormattedDistance} ({entry.CardinalDirection})";
            }
            else
            {
                FormattedDistance = entry.FormattedDistance;
            }
        }

        private void ApplyToUi()
        {
            if (GPSCoordinates != null)
            {
                // When only the legacy single Text field is wired, include the live mountain distance inline
                if (mountainInfoText == null && distanceText == null && !string.IsNullOrEmpty(FormattedDistance))
                {
                    GPSCoordinates.text = $"{FormattedCoordinates}\n{FormattedMountainInfo}\nOddaljenost: {FormattedDistance}";
                }
                else
                {
                    GPSCoordinates.text = FormattedCoordinates;
                }
            }

            if (gpsStatusText != null)
            {
                gpsStatusText.text = FormattedStatus;
            }

            if (mountainInfoText != null)
            {
                mountainInfoText.text = FormattedMountainInfo;
            }

            if (distanceText != null)
            {
                distanceText.text = FormattedDistance;
            }

            OnOverlayUpdated?.Invoke(
                FormattedCoordinates,
                FormattedStatus,
                FormattedMountainInfo,
                FormattedDistance
            );
        }

        private void Subscribe()
        {
            GPS activeGps = GetActiveGps();
            if (activeGps != null && subscribedGps != activeGps)
            {
                if (subscribedGps != null)
                {
                    subscribedGps.OnLocationUpdated -= HandleLocationUpdated;
                    subscribedGps.OnStatusChanged -= HandleStatusChanged;
                }

                subscribedGps = activeGps;
                subscribedGps.OnLocationUpdated += HandleLocationUpdated;
                subscribedGps.OnStatusChanged += HandleStatusChanged;
            }

            PrepareData activePrepareData = GetActivePrepareData();
            if (activePrepareData != null && subscribedPrepareData != activePrepareData)
            {
                if (subscribedPrepareData != null)
                {
                    subscribedPrepareData.OnSelectedMountainChanged -= HandleSelectedMountainChanged;
                }

                subscribedPrepareData = activePrepareData;
                subscribedPrepareData.OnSelectedMountainChanged += HandleSelectedMountainChanged;
            }
        }

        private void Unsubscribe()
        {
            if (subscribedGps != null)
            {
                subscribedGps.OnLocationUpdated -= HandleLocationUpdated;
                subscribedGps.OnStatusChanged -= HandleStatusChanged;
                subscribedGps = null;
            }

            if (subscribedPrepareData != null)
            {
                subscribedPrepareData.OnSelectedMountainChanged -= HandleSelectedMountainChanged;
                subscribedPrepareData = null;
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

        private PrepareData GetActivePrepareData()
        {
            if (prepareData != null)
            {
                return prepareData;
            }

#if UNITY_2023_1_OR_NEWER
            return FindAnyObjectByType<PrepareData>();
#else
            return FindObjectOfType<PrepareData>();
#endif
        }

        private void HandleLocationUpdated(double lat, double lon) => RefreshOverlay();

        private void HandleStatusChanged(GpsStatus status, string message) => RefreshOverlay();

        private void HandleSelectedMountainChanged(MountainDistanceEntry entry) => RefreshOverlay();
    }
}
