using System.Globalization;
using UnityEngine;

// TEST – izmišljeni podatki o gorah.
// Za samostojni preizkus modula prebere lokalno datoteko JSON.

public class LocalMountainSource : MountainSource
{
    [SerializeField] TextAsset jsonFile;

    [System.Serializable]
    class TestFile
    {
        public bool testData;
        public Row[] mountains;
    }

    [System.Serializable]
    class Row
    {
        public string id, name, region, modelPrefabId, description, elevationMeters, latitude, longitude;

        public MountainData Parse()
        {
            var culture = CultureInfo.InvariantCulture;
            if (!int.TryParse(elevationMeters, NumberStyles.Integer, culture, out int height) ||
                !double.TryParse(latitude, NumberStyles.Float, culture, out double lat) ||
                !double.TryParse(longitude, NumberStyles.Float, culture, out double lon))
                return null;

            return new MountainData
            {
                id = id, name = name, region = region, modelPrefabId = modelPrefabId, description = description,
                elevationMeters = height, latitude = lat, longitude = lon
            };
        }
    }

    public override bool IsTestData => true;

    void Awake()
    {
        var records = Read(jsonFile);
        Publish(records == null ? null : System.Array.ConvertAll(records, row => row?.Parse()));
        if (records == null || records.Length == 0)
            Debug.LogWarning("Hribovc: testni podatki manjkajo ali niso veljavni.");
    }

    static Row[] Read(TextAsset file)
    {
        if (file == null || string.IsNullOrWhiteSpace(file.text))
            return null;

        try
        {
            var root = JsonUtility.FromJson<TestFile>(file.text);
            return root != null && root.testData ? root.mountains : null;
        }
        catch (System.ArgumentException)
        {
            return null;
        }
    }
}
