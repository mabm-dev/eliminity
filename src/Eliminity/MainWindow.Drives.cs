using System.IO;
using System.Windows;
using Eliminity.Models;
using Eliminity.Services;

namespace Eliminity;

public partial class MainWindow
{
    private bool _updatingDrives;

    private void RefreshDrives()
    {
        _updatingDrives = true;
        try
        {
            var drives = DriveInventoryService.GetAvailableDrives();
            DrivesBox.ItemsSource = drives;
            SyncSelectedDrive(TargetPathBox.Text);
        }
        finally
        {
            _updatingDrives = false;
        }
    }

    private void SyncSelectedDrive(string? path)
    {
        if (DrivesBox.ItemsSource is not DriveSummary[] drives)
            return;
        string? root = null;
        try
        {
            var trimmed = path?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && Path.IsPathFullyQualified(trimmed))
                root = Path.GetPathRoot(trimmed);
        }
        catch (ArgumentException) { }

        _updatingDrives = true;
        try
        {
            DrivesBox.SelectedItem = root is null
                ? null
                : drives.FirstOrDefault(d => StringComparer.OrdinalIgnoreCase.Equals(d.RootPath, root));
        }
        finally
        {
            _updatingDrives = false;
        }
    }

    private void RefreshDrives_Click(object sender, RoutedEventArgs e) => RefreshDrives();

    private void DrivesBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingDrives || DrivesBox.SelectedItem is not DriveSummary drive)
            return;
        TargetPathBox.Text = drive.RootPath;
    }

    private void TargetPathBox_TextChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        SyncSelectedDrive(TargetPathBox.Text);
        RefreshInstalledAppsDriveMatch();
    }
}
