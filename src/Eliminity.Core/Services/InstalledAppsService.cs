using System.IO;
using Eliminity.Models;
using Microsoft.Win32;

namespace Eliminity.Services;

public static class InstalledAppsService
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static InstalledApp[] GetInstalledApps()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<InstalledApp>();

        ReadHive(RegistryHive.LocalMachine, RegistryView.Registry64, seen, apps);
        ReadHive(RegistryHive.LocalMachine, RegistryView.Registry32, seen, apps);
        ReadHive(RegistryHive.CurrentUser, RegistryView.Default, seen, apps);

        return apps
            .OrderByDescending(app => app.EstimatedBytes ?? -1)
            .ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public static void UpdateSelectedDriveStatus(IEnumerable<InstalledApp> apps, string? targetPath)
    {
        var selectedRoot = TryGetRoot(targetPath);
        foreach (var app in apps)
        {
            if (string.IsNullOrWhiteSpace(selectedRoot))
            {
                app.OnSelectedDrive = "—";
                continue;
            }
            var appRoot = TryGetRoot(app.InstallLocation);
            app.OnSelectedDrive = string.IsNullOrWhiteSpace(appRoot)
                ? "Desconocida"
                : string.Equals(appRoot, selectedRoot, StringComparison.OrdinalIgnoreCase)
                    ? "Sí"
                    : "No";
        }
    }

    private static void ReadHive(RegistryHive hive, RegistryView view, HashSet<string> seen, List<InstalledApp> apps)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = baseKey.OpenSubKey(UninstallPath);
            if (uninstall is null)
                return;

            foreach (var subKeyName in uninstall.GetSubKeyNames())
            {
                try
                {
                    using var key = uninstall.OpenSubKey(subKeyName);
                    if (key is null)
                        continue;
                    if (key.GetValue("SystemComponent") is int systemComponent && systemComponent == 1)
                        continue;

                    var name = (key.GetValue("DisplayName") as string)?.Trim();
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    var version = (key.GetValue("DisplayVersion") as string)?.Trim() ?? "";
                    var publisher = (key.GetValue("Publisher") as string)?.Trim() ?? "";
                    var location = ResolveInstallLocation(key);
                    var installDate = FormatInstallDate(key.GetValue("InstallDate") as string);
                    long? estimatedBytes = key.GetValue("EstimatedSize") switch
                    {
                        int kb when kb > 0 => kb * 1024L,
                        long kb when kb > 0 => kb * 1024L,
                        _ => null
                    };

                    var dedupKey = $"{name}|{version}|{location}";
                    if (!seen.Add(dedupKey))
                        continue;

                    apps.Add(new InstalledApp(name, version, publisher, estimatedBytes, location, installDate));
                }
                catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    private static string ResolveInstallLocation(RegistryKey key)
    {
        var location = CleanPath(key.GetValue("InstallLocation") as string);
        if (!string.IsNullOrWhiteSpace(location))
            return location;

        var rawIcon = (key.GetValue("DisplayIcon") as string)?.Trim();
        if (!string.IsNullOrWhiteSpace(rawIcon))
        {
            var comma = rawIcon.LastIndexOf(',');
            if (comma >= 0 && int.TryParse(rawIcon[(comma + 1)..].Trim(), out _))
                rawIcon = rawIcon[..comma];
            var icon = CleanPath(rawIcon);
            if (!string.IsNullOrWhiteSpace(icon))
                return Path.GetDirectoryName(icon) ?? icon;
        }
        return "";
    }

    private static string CleanPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var trimmed = raw.Trim().Trim('"');
        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return "";
        return Path.IsPathFullyQualified(trimmed) ? Path.TrimEndingDirectorySeparator(trimmed) : "";
    }

    private static string FormatInstallDate(string? raw)
    {
        if (raw is { Length: 8 } &&
            int.TryParse(raw[..4], out var year) &&
            int.TryParse(raw[4..6], out var month) &&
            int.TryParse(raw[6..8], out var day) &&
            year is >= 1990 and <= 2100 && month is >= 1 and <= 12 && day is >= 1 and <= 31)
            return $"{year:D4}-{month:D2}-{day:D2}";
        return "";
    }

    private static string? TryGetRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var trimmed = path.Trim();
            return Path.IsPathFullyQualified(trimmed) ? Path.GetPathRoot(trimmed) : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
