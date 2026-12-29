using System;
using System.Collections.Generic;

namespace Hribovc.AR.Location
{
    /// <summary>
    /// Serializable mountain entity shared between the Hribovc backend loader,
    /// the GPS/distance module, the 3D prefab catalogue, and the AR UI.
    /// </summary>
    [Serializable]
    public class MountainData
    {
        public string id = string.Empty;
        public string name = string.Empty;
        public string region = string.Empty;
        public int elevationMeters;
        public double latitude;
        public double longitude;
        public string description = string.Empty;
        public string modelPrefabId = string.Empty;

        public bool HasValidCoordinates =>
            !double.IsNaN(latitude) &&
            !double.IsInfinity(latitude) &&
            !double.IsNaN(longitude) &&
            !double.IsInfinity(longitude) &&
            latitude >= -90.0 &&
            latitude <= 90.0 &&
            longitude >= -180.0 &&
            longitude <= 180.0;
    }

    /// <summary>
    /// Wrapper class for Unity JsonUtility deserialization of a mountain list.
    /// Expected JSON format: { "mountains": [ { ... }, ... ] }.
    /// </summary>
    [Serializable]
    public class MountainCollection
    {
        public List<MountainData> mountains = new List<MountainData>();
    }
}
