using System.IO;
using Eliminity.Models;

namespace Eliminity.Services;

public static class DriveInventoryService
{
    public static DriveSummary[] GetAvailableDrives()
    {
        var drives = new List<DriveSummary>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                continue;
            try
            {
                if (!drive.IsReady)
                    continue;
                var kind = drive.DriveType == DriveType.Removable ? "USB" : "Interna";
                drives.Add(new DriveSummary(
                    drive.Name,
                    drive.VolumeLabel ?? "",
                    kind,
                    drive.TotalSize,
                    drive.AvailableFreeSpace));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return drives.OrderBy(drive => drive.RootPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string? GetVolumeLabel(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root))
                return null;
            var info = new DriveInfo(root);
            return info.IsReady && !string.IsNullOrWhiteSpace(info.VolumeLabel) ? info.VolumeLabel : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
