using System.Windows;
using Eliminity.Services;

namespace Eliminity;

public partial class MainWindow
{
    private readonly RecentReportStore _recentStore = RecentReportStore.ForCurrentUser();
    private bool _recentBusy;
    private int _recentRevision;

    private async Task LoadRecentReportsAsync()
    {
        var revision = _recentRevision;
        RecentStatusText.Text = "Cargando análisis recientes…";
        try
        {
            var reports = await Task.Run(_recentStore.Load);
            if (revision == _recentRevision)
                ShowRecentReports(reports);
        }
        catch (Exception exception) when (IsReportError(exception))
        {
            if (revision == _recentRevision)
                RecentStatusText.Text = "No se pudo leer la lista. Puedes abrir un informe con Abrir análisis.";
        }
    }

    private async Task RememberRecentReportAsync(string path, string root, ScanReportData data)
    {
        var revision = ++_recentRevision;
        var recent = RecentReport.FromReport(path, root, data);
        try
        {
            var reports = await Task.Run(() => _recentStore.Remember(recent));
            if (revision == _recentRevision)
                ShowRecentReports(reports, path);
        }
        catch (Exception exception) when (IsReportError(exception))
        {
            if (revision == _recentRevision)
                RecentStatusText.Text = "El informe está disponible. No se pudo actualizar la lista de recientes.";
        }
    }

    private void ShowRecentReports(RecentReport[] reports, string? selectedPath = null)
    {
        RecentReportsGrid.ItemsSource = reports;
        RecentReportsGrid.SelectedItem = reports.FirstOrDefault(report =>
            StringComparer.OrdinalIgnoreCase.Equals(report.Path, selectedPath)) ?? reports.FirstOrDefault();
        RecentStatusText.Text = reports.Length == 0
            ? "Guarda un análisis o abre un informe existente para que aparezca aquí."
            : "Selecciona un análisis para volver a la vista guardada.";
        UpdateRecentButtons();
    }

    private async void ContinueReview_Click(object sender, RoutedEventArgs e)
    {
        if (!_recentBusy && RecentReportsGrid.SelectedItem is RecentReport report)
            await OpenReportAsync(report.Path);
    }

    private async void ForgetRecent_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy || _scanCancellation is not null || _recentBusy ||
            RecentReportsGrid.SelectedItem is not RecentReport report)
            return;
        _recentRevision++;
        _recentBusy = true;
        SetScanning(false);
        try
        {
            var remaining = await Task.Run(() => _recentStore.Forget(report.Path));
            ShowRecentReports(remaining);
        }
        catch (Exception exception) when (IsReportError(exception))
        {
            RecentStatusText.Text = "No se pudo quitar la entrada de la lista.";
        }
        finally
        {
            _recentBusy = false;
            SetScanning(false);
        }
    }

    private void RecentSelection_Changed(object sender, RoutedEventArgs e) => UpdateRecentButtons();

    private void UpdateRecentButtons()
    {
        if (ContinueReviewButton is null || ForgetRecentButton is null)
            return;
        var enabled = !_reportBusy && _scanCancellation is null && !_recentBusy &&
            RecentReportsGrid?.SelectedItem is RecentReport;
        ContinueReviewButton.IsEnabled = ForgetRecentButton.IsEnabled = enabled;
    }
}
