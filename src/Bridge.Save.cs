using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static object SaveStation(Station station, StationSaveRequest request)
    {
        RequireEditableStation(station, request.StationId);
        var file = station.FileInfo;
        // .rsstnx = station inside a RobotStudio 2026 project (Polohovadlo.rsproj\Station\*.rsstnx).
        var extension = System.IO.Path.GetExtension(file?.FullName ?? "");
        if (file == null || !string.Equals(file.FullName, request.ExpectedStationFile, StringComparison.OrdinalIgnoreCase) ||
            !(string.Equals(extension, ".rsstn", StringComparison.OrdinalIgnoreCase) || string.Equals(extension, ".rsstnx", StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Expected the current .rsstn/.rsstnx file; refresh status. Save As is not supported");
        file.Refresh();
        if (!file.Exists || file.IsReadOnly)
            throw new SceneConflictException("Current station file must exist and be writable");
        foreach (var controller in station.VirtualControllers)
        {
            var observed = ObserveController(controller);
            if (!observed.Available || observed.Rapid != "Stopped")
                throw new SceneConflictException("Station save requires confirmed stopped RAPID for every station controller");
        }
        var wasDirty = station.IsDirty;
        if (wasDirty) station.Save();
        if (station.IsDirty || !ReferenceEquals(Station.ActiveStation, station))
            throw new InvalidOperationException("Station save outcome must be inspected");
        file.Refresh();
        if (!file.Exists) throw new System.IO.IOException("Saved station file not found");
        return new { stationId = station.UniqueId, stationFile = file.FullName, saved = true, stationDirty = false,
            wasDirty, controllerDataSaved = false };
    }
}
