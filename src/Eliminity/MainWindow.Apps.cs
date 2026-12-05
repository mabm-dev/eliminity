using System.Diagnostics;
using System.Windows;
using Eliminity.Models;
using Eliminity.Services;

namespace Eliminity;

public partial class MainWindow
{
    private InstalledApp[]? _installedApps;
    private bool _appsLoading;

    private async Task EnsureInstalledAppsLoadedAsync(bool forceReload = false)
    {
        if (_appsLoading || (_installedApps is not null && !forceReload))
            return;

        _appsLoading = true;
        RefreshAppsButton.IsEnabled = false;
        AppsStatusText.Text = "Consultando inventario de aplicaciones de Windows…";
        try
        {
            var apps = await Task.Run(InstalledAppsService.GetInstalledApps);
            _installedApps = apps;
            RefreshInstalledAppsDriveMatch();
            ApplyAppsFilter();
        }
        catch (Exception exception)
        {
            AppsStatusText.Text = $"No se pudo leer el inventario de aplicaciones: {exception.Message}";
        }
        finally
        {
            _appsLoading = false;
            RefreshAppsButton.IsEnabled = true;
        }
    }

    private void RefreshInstalledAppsDriveMatch()
    {
        if (_installedApps is null)
            return;
        InstalledAppsService.UpdateSelectedDriveStatus(_installedApps, TargetPathBox.Text);
        ApplyAppsFilter();
    }

    private void ApplyAppsFilter()
    {
        if (_installedApps is null || InstalledAppsGrid is null)
            return;
        var query = AppsSearchBox?.Text.Trim() ?? "";
        var onlySelectedDrive = AppsDriveOnlyCheck?.IsChecked == true;
        var filtered = _installedApps.Where(app =>
        {
            if (onlySelectedDrive && app.OnSelectedDrive != "Sí")
                return false;
            if (query.Length == 0)
                return true;
            return app.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || app.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase)
                || app.InstallLocation.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToArray();

        InstalledAppsGrid.ItemsSource = filtered;
        AppsStatusText.Text = $"{filtered.Length:N0} de {_installedApps.Length:N0} aplicaciones registradas · " +
            "La fecha de instalación no demuestra falta de uso. Retira aplicaciones solo desde Windows.";
    }

    private async void RefreshApps_Click(object sender, RoutedEventArgs e) =>
        await EnsureInstalledAppsLoadedAsync(forceReload: true);

    private void AppsFilter_Changed(object sender, RoutedEventArgs e) => ApplyAppsFilter();

    private void OpenAppLocation_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledAppsGrid.SelectedItem is not InstalledApp app || string.IsNullOrWhiteSpace(app.InstallLocation))
        {
            MessageBox.Show(this, "Selecciona una aplicación con ubicación conocida.", "Aplicaciones");
            return;
        }
        OpenPathInExplorer(this, app.InstallLocation, preferSelectFile: false);
    }

    private void CopyAppLocation_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledAppsGrid.SelectedItem is InstalledApp app && !string.IsNullOrWhiteSpace(app.InstallLocation))
            TryCopyToClipboard(app.InstallLocation);
    }

    private void OpenWindowsAppsSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:appsfeatures",
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "No se pudo abrir Configuración de Windows",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
