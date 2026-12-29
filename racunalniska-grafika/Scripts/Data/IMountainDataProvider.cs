using System;
using System.Collections.Generic;

namespace Hribovc.AR.Location
{
    /// <summary>
    /// Data source contract consumed by PrepareData.
    /// LoadFromData (backend API + local cache integration) should implement
    /// this interface so location ranking and AR UI work without changes.
    /// </summary>
    public interface IMountainDataProvider
    {
        IReadOnlyList<MountainData> Mountains { get; }
        bool IsLoaded { get; }

        event Action<IReadOnlyList<MountainData>> OnMountainsLoaded;
        event Action<string> OnLoadError;

        void LoadMountains();
    }
}
