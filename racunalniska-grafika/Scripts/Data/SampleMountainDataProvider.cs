using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Hribovc.AR.Location
{
    /// <summary>
    /// Lightweight local mountain provider for testing the GPS & distance module
    /// before the Hribovc backend LoadFromData integration is attached.
    /// </summary>
    public class SampleMountainDataProvider : MonoBehaviour, IMountainDataProvider
    {
        [Header("Local Data Source")]
        [Tooltip("Optional TextAsset pointing to Data/sample-mountains.json.")]
        [SerializeField] private TextAsset sampleJsonAsset = null;

        [Tooltip("Fallback filename looked up inside StreamingAssets if no TextAsset is assigned.")]
        [SerializeField] private string streamingAssetsFileName = "sample-mountains.json";

        [SerializeField] private bool loadOnStart = true;

        private readonly List<MountainData> mountains = new List<MountainData>();

        public IReadOnlyList<MountainData> Mountains => mountains;
        public bool IsLoaded { get; private set; }

        public event Action<IReadOnlyList<MountainData>> OnMountainsLoaded;
        public event Action<string> OnLoadError;

        private void Start()
        {
            if (loadOnStart)
            {
                LoadMountains();
            }
        }

        public void LoadMountains()
        {
            try
            {
                string json = ReadSampleJson();
                if (!string.IsNullOrWhiteSpace(json))
                {
                    MountainCollection parsed = JsonUtility.FromJson<MountainCollection>(json);
                    if (parsed != null && parsed.mountains != null && parsed.mountains.Count > 0)
                    {
                        SetLoadedMountains(parsed.mountains);
                        return;
                    }
                }

                // Built-in fallback matching the peaks listed in the project work plan
                SetLoadedMountains(CreateDefaultFallbackMountains());
            }
            catch (Exception ex)
            {
                string message = $"Napaka pri branju vzorčnih gora: {ex.Message}";
                Debug.LogWarning($"[SampleMountainDataProvider] {message}");
                OnLoadError?.Invoke(message);
                SetLoadedMountains(CreateDefaultFallbackMountains());
            }
        }

        private string ReadSampleJson()
        {
            if (sampleJsonAsset != null && !string.IsNullOrWhiteSpace(sampleJsonAsset.text))
            {
                return sampleJsonAsset.text;
            }

            if (!string.IsNullOrWhiteSpace(streamingAssetsFileName))
            {
                string filePath = Path.Combine(Application.streamingAssetsPath, streamingAssetsFileName);
                if (File.Exists(filePath))
                {
                    return File.ReadAllText(filePath);
                }
            }

            return null;
        }

        private void SetLoadedMountains(IEnumerable<MountainData> source)
        {
            mountains.Clear();
            foreach (MountainData mountain in source)
            {
                if (mountain != null && mountain.HasValidCoordinates)
                {
                    mountains.Add(mountain);
                }
            }

            IsLoaded = true;
            OnMountainsLoaded?.Invoke(mountains);
        }

        private static List<MountainData> CreateDefaultFallbackMountains()
        {
            return new List<MountainData>
            {
                new MountainData
                {
                    id = "triglav",
                    name = "Triglav",
                    region = "Julijske Alpe",
                    elevationMeters = 2864,
                    latitude = 46.3789,
                    longitude = 13.8367,
                    description = "Najvišji vrh Slovenije v osrčju Julijskih Alp.",
                    modelPrefabId = "triglav"
                },
                new MountainData
                {
                    id = "pohorje",
                    name = "Pohorje (Črni vrh)",
                    region = "Pohorje",
                    elevationMeters = 1543,
                    latitude = 46.4878,
                    longitude = 15.2383,
                    description = "Najvišji vrh Pohorja z razglednimi gozdnimi potmi.",
                    modelPrefabId = "pohorje"
                },
                new MountainData
                {
                    id = "smarna-gora",
                    name = "Šmarna gora",
                    region = "Polhograjsko hribovje",
                    elevationMeters = 669,
                    latitude = 46.1292,
                    longitude = 14.4675,
                    description = "Priljubljena izletniška točka severno od Ljubljane.",
                    modelPrefabId = "smarna-gora"
                },
                new MountainData
                {
                    id = "grintovec",
                    name = "Grintovec",
                    region = "Kamniško-Savinjske Alpe",
                    elevationMeters = 2558,
                    latitude = 46.3572,
                    longitude = 14.5356,
                    description = "Najvišji vrh Kamniško-Savinjskih Alp.",
                    modelPrefabId = "grintovec"
                },
                new MountainData
                {
                    id = "mangart",
                    name = "Mangart",
                    region = "Julijske Alpe",
                    elevationMeters = 2679,
                    latitude = 46.4394,
                    longitude = 13.6544,
                    description = "Razgleden visokogorski vrh na meji z Italijo.",
                    modelPrefabId = "mangart"
                }
            };
        }
    }
}
