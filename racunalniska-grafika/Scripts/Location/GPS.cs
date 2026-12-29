using System;
using System.Collections;
using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace Hribovc.AR.Location
{
    public enum GpsStatus
    {
        Idle,
        RequestingPermission,
        PermissionDenied,
        DisabledByUser,
        Initializing,
        Running,
        TimedOut,
        Failed,
        Simulated
    }

    /// <summary>
    /// Singleton GPS service for the Hribovc AR module.
    /// Handles Android/iOS location permissions, user-facing status feedback,
    /// configurable polling intervals, clean shutdown, and Unity Editor simulation.
    /// </summary>
    public class GPS : MonoBehaviour
    {
        public static GPS Instance { get; private set; }

        [Header("GPS Configuration")]
        [SerializeField] private bool autoStart = true;
        [SerializeField] private bool persistAcrossScenes = true;
        [SerializeField, Min(0.5f)] private float updateIntervalSeconds = 3f;
        [SerializeField, Min(1f)] private float desiredAccuracyInMeters = 10f;
        [SerializeField, Min(0f)] private float updateDistanceInMeters = 5f;
        [SerializeField, Min(5)] private int initializationTimeoutSeconds = 20;
        [SerializeField, Min(5f)] private float permissionWaitTimeoutSeconds = 15f;

        [Header("Editor Simulation")]
        [Tooltip("Provides simulated coordinates inside Unity Editor so AR UI and distance sorting can be tested without a phone.")]
        [SerializeField] private bool simulateInEditor = true;
        [SerializeField] private double simulatedLatitude = 46.5547;   // Maribor
        [SerializeField] private double simulatedLongitude = 15.6459;  // Maribor
        [SerializeField] private double simulatedAltitude = 275.0;

        // Public fields preserved for backwards compatibility with the starter scripts
        public double latitude;
        public double longitude;
        public double altitude;
        public float horizontalAccuracy;
        public double lastUpdateTimestamp;

        public GpsStatus Status { get; private set; } = GpsStatus.Idle;
        public string StatusMessage { get; private set; } = "GPS čaka na zagon.";
        public bool HasValidLocation { get; private set; }
        public bool SimulateInEditor => simulateInEditor;
        public float PermissionWaitTimeoutSeconds => permissionWaitTimeoutSeconds;
        public float UpdateIntervalSeconds
        {
            get => updateIntervalSeconds;
            set => updateIntervalSeconds = Mathf.Max(0.5f, value);
        }

        public event Action<double, double> OnLocationUpdated;
        public event Action<GpsStatus, string> OnStatusChanged;

        private Coroutine startRoutine;
        private Coroutine pollRoutine;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            if (persistAcrossScenes)
            {
                DontDestroyOnLoad(gameObject);
            }
        }

        private void Start()
        {
            if (autoStart)
            {
                StartGps();
            }
        }

        private void OnDestroy()
        {
            StopGps();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        /// <summary>
        /// Starts (or restarts) the location service. Can be invoked by UI retry buttons
        /// after the user enables GPS or grants permissions.
        /// </summary>
        public void StartGps()
        {
            StopGps();
            startRoutine = StartCoroutine(StartLocationService());
        }

        /// <summary>
        /// Stops GPS polling and releases the device location service.
        /// </summary>
        public void StopGps()
        {
            if (startRoutine != null)
            {
                StopCoroutine(startRoutine);
                startRoutine = null;
            }

            if (pollRoutine != null)
            {
                StopCoroutine(pollRoutine);
                pollRoutine = null;
            }

            if (Input.location.status == LocationServiceStatus.Running ||
                Input.location.status == LocationServiceStatus.Initializing)
            {
                Input.location.Stop();
            }
        }

        /// <summary>
        /// Immediately reads the latest coordinates from the active GPS service
        /// or emits the simulated position when in simulation mode.
        /// </summary>
        public void RefreshLocationNow()
        {
            if (Status == GpsStatus.Simulated)
            {
                ApplyLocation(simulatedLatitude, simulatedLongitude, simulatedAltitude, 5f, Time.realtimeSinceStartup);
                return;
            }

            if (Input.location.status == LocationServiceStatus.Running)
            {
                ReadFromDeviceLocation();
            }
        }

        /// <summary>
        /// Sets manual/simulated GPS coordinates (useful in Unity Editor or automated tests).
        /// </summary>
        public void SetSimulatedLocation(double lat, double lon, double alt = 0.0)
        {
            simulatedLatitude = lat;
            simulatedLongitude = lon;
            simulatedAltitude = alt;
            SetStatus(GpsStatus.Simulated, "Simulirana GPS lokacija (Editor / testni način).");
            ApplyLocation(lat, lon, alt, 5f, Time.realtimeSinceStartup);
        }

        private IEnumerator StartLocationService()
        {
#if UNITY_EDITOR
            if (simulateInEditor)
            {
                SetSimulatedLocation(simulatedLatitude, simulatedLongitude, simulatedAltitude);
                pollRoutine = StartCoroutine(UpdateSimulatedGPS());
                startRoutine = null;
                yield break;
            }
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.FineLocation))
            {
                SetStatus(GpsStatus.RequestingPermission, "Prošnja za dovoljenje za GPS lokacijo ...");
                Permission.RequestUserPermission(Permission.FineLocation);

                float waited = 0f;
                while (!Permission.HasUserAuthorizedPermission(Permission.FineLocation) && waited < permissionWaitTimeoutSeconds)
                {
                    yield return new WaitForSeconds(0.5f);
                    waited += 0.5f;
                }

                if (!Permission.HasUserAuthorizedPermission(Permission.FineLocation))
                {
                    SetStatus(
                        GpsStatus.PermissionDenied,
                        "Dovoljenje za GPS lokacijo je zavrnjeno. Omogoči dostop do lokacije v nastavitvah aplikacije."
                    );
                    startRoutine = null;
                    yield break;
                }
            }
#endif

            if (!Input.location.isEnabledByUser)
            {
                SetStatus(
                    GpsStatus.DisabledByUser,
                    "GPS je izklopljen. Vklopi lokacijske storitve v nastavitvah naprave."
                );
                startRoutine = null;
                yield break;
            }

            SetStatus(GpsStatus.Initializing, "Pridobivanje GPS signala ...");
            Input.location.Start(desiredAccuracyInMeters, updateDistanceInMeters);

            int remainingWait = initializationTimeoutSeconds;
            while (Input.location.status == LocationServiceStatus.Initializing && remainingWait > 0)
            {
                yield return new WaitForSeconds(1f);
                remainingWait--;
            }

            if (remainingWait <= 0 && Input.location.status == LocationServiceStatus.Initializing)
            {
                Input.location.Stop();
                SetStatus(
                    GpsStatus.TimedOut,
                    "Čas čakanja na GPS signal je potekel. Premakni se na odprto in poskusi znova."
                );
                startRoutine = null;
                yield break;
            }

            if (Input.location.status == LocationServiceStatus.Failed)
            {
                SetStatus(
                    GpsStatus.Failed,
                    "Inicializacija GPS lokacije ni uspela. Preveri nastavitve naprave."
                );
                startRoutine = null;
                yield break;
            }

            SetStatus(GpsStatus.Running, "GPS aktiven.");
            ReadFromDeviceLocation();
            pollRoutine = StartCoroutine(UpdateGPS());
            startRoutine = null;
        }

        private IEnumerator UpdateGPS()
        {
            while (true)
            {
                yield return new WaitForSeconds(Mathf.Max(0.5f, updateIntervalSeconds));

                if (!Input.location.isEnabledByUser)
                {
                    HasValidLocation = false;
                    SetStatus(
                        GpsStatus.DisabledByUser,
                        "GPS je bil izklopljen. Vklopi lokacijske storitve."
                    );
                    Input.location.Stop();
                    pollRoutine = null;
                    yield break;
                }

                if (Input.location.status == LocationServiceStatus.Running)
                {
                    ReadFromDeviceLocation();
                }
                else if (Input.location.status == LocationServiceStatus.Failed)
                {
                    SetStatus(GpsStatus.Failed, "Povezava z GPS storitvijo je bila prekinjena.");
                    pollRoutine = null;
                    yield break;
                }
            }
        }

        private IEnumerator UpdateSimulatedGPS()
        {
            while (Status == GpsStatus.Simulated)
            {
                yield return new WaitForSeconds(Mathf.Max(0.5f, updateIntervalSeconds));
                ApplyLocation(simulatedLatitude, simulatedLongitude, simulatedAltitude, 5f, Time.realtimeSinceStartup);
            }
        }

        private void ReadFromDeviceLocation()
        {
            LocationInfo data = Input.location.lastData;
            ApplyLocation(
                data.latitude,
                data.longitude,
                data.altitude,
                data.horizontalAccuracy,
                data.timestamp
            );
        }

        private void ApplyLocation(double lat, double lon, double alt, float accuracy, double timestamp)
        {
            if (double.IsNaN(lat) || double.IsNaN(lon) ||
                lat < -90.0 || lat > 90.0 || lon < -180.0 || lon > 180.0)
            {
                return;
            }

            latitude = lat;
            longitude = lon;
            altitude = alt;
            horizontalAccuracy = accuracy;
            lastUpdateTimestamp = timestamp;
            HasValidLocation = true;

            OnLocationUpdated?.Invoke(latitude, longitude);
        }

        private void SetStatus(GpsStatus newStatus, string message)
        {
            Status = newStatus;
            StatusMessage = message;
            Debug.Log($"[GPS] {newStatus}: {message}");
            OnStatusChanged?.Invoke(newStatus, message);
        }
    }
}
