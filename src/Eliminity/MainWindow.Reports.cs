using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using Eliminity.Models;
using Eliminity.Services;
using Microsoft.Win32;

namespace Eliminity;

public partial class MainWindow
{
    private const string ReportFilter = "Análisis de Eliminity (*.eliminity)|*.eliminity";
    private bool _reportBusy;
    private DateTimeOffset _scanDate;
    private string? _scanMachineName;
    private string? _scanVolumeLabel;
    private bool _scanIsPartial;
    private ScanProgress? _lastProgress;

    private async void SaveReport_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy || _scanIndex is not { } index)
            return;
        var dialog = new SaveFileDialog
        {
            Title = "Guardar análisis local",
            Filter = ReportFilter,
            DefaultExt = ".eliminity",
            FileName = $"Eliminity-{_scanDate:yyyy-MM-dd-HHmm}.eliminity"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var view = new ScanReportView(_explorerPath ?? index.Root, _filters.Extension,
            _filters.MinimumMiB, _filters.Before, ExplorerTab.IsSelected, DuplicatesTab.IsSelected, ReviewTab.IsSelected,
            (ReviewGrid.SelectedItem as ManualReview)?.File.ElementId, CoverageTab.IsSelected, _filters.NameContains);
        var data = new ScanReportData(_scanDate, _scanIsPartial, _lastProgress?.FilesVisited ?? 0,
            _lastProgress?.BytesVisited ?? 0, _lastProgress?.Skipped ?? 0,
            _results.ToArray(), _pendingQueries.Values.ToArray(),
            _reviews.ToDictionary(entry => entry.Key, entry => PreferredReview(entry.Value.Values)), view,
            _reviews.Values.SelectMany(projects => projects.Values).ToArray(), _manualReviews.Values.ToArray(),
            _scanIssues, _scanMachineName ?? Environment.MachineName, _scanVolumeLabel);
        var previousStatus = StatusText.Text;
        SetReportBusy(true, "Guardando análisis…");
        try
        {
            await Task.Run(() => ScanReportStore.Save(dialog.FileName, index, data));
            _sessionDirty = false;
            StatusText.Text = $"Análisis {(_scanIsPartial ? "parcial" : "completo")} guardado · {Path.GetFileName(dialog.FileName)}";
            await RememberRecentReportAsync(dialog.FileName, index.Root, data);
        }
        catch (Exception exception) when (IsReportError(exception))
        {
            StatusText.Text = previousStatus;
            MessageBox.Show(this, exception.Message, "No se pudo guardar el análisis", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetReportBusy(false);
        }
    }

    private async void OpenReport_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy || _scanCancellation is not null)
            return;
        var dialog = new OpenFileDialog { Title = "Abrir análisis local", Filter = ReportFilter };
        if (dialog.ShowDialog(this) != true)
            return;
        await OpenReportAsync(dialog.FileName);
    }

    private async Task OpenReportAsync(string path)
    {
        if (_reportBusy || _scanCancellation is not null || !ConfirmDiscardUnsavedChanges())
            return;
        var previousStatus = StatusText.Text;
        SetReportBusy(true, "Abriendo análisis guardado…");
        try
        {
            var (index, data) = await Task.Run(() => ScanReportStore.Open(path));
            _fileSearchCancellation?.Cancel();
            _fileSearchCancellation = null;
            _scanIndex = index;
            _scanDate = data.ScanDate;
            _scanMachineName = data.MachineName;
            _scanVolumeLabel = data.VolumeLabel;
            _scanIsPartial = data.IsPartial;
            _results.Clear();
            foreach (var item in data.Findings)
                _results.Add(item);
            _pendingQueries.Clear();
            foreach (var query in data.Queries)
                _pendingQueries[query.QueryId] = query;
            _reviews.Clear();
            foreach (var review in data.ProjectReviews ?? data.Reviews.Values.ToArray())
                RecordReview(review);
            _manualReviews.Clear();
            _sessionDirty = false;
            foreach (var review in data.ManualReviews ?? [])
                _manualReviews[review.File.ElementId] = review;
            foreach (var item in _results)
                ApplyReview(item);
            UpdateFindingsFilter();
            RefreshReviewList();

            TargetPathBox.Text = index.Root;
            var topFolders = index.GetChildren(index.Root).Take(5).ToArray();
            FolderSummaryBox.ItemsSource = topFolders;
            FolderSummaryBox.SelectedIndex = topFolders.Length > 0 ? 0 : -1;
            _lastProgress = new ScanProgress(data.FilesVisited, data.Findings.Length, data.Skipped,
                data.BytesVisited, index.Root, false, topFolders);
            ShowTotals(index.Root, data.FilesVisited, data.BytesVisited, data.Findings.Length, data.Skipped);
            LocalSummaryText.Text = data.IsPartial ? "Resumen parcial por subcarpeta." : "Subcarpetas principales por tamaño contabilizado.";
            var machineSuffix = string.IsNullOrWhiteSpace(data.MachineName) ? "" : $" · Equipo: {data.MachineName}";
            var volumeSuffix = string.IsNullOrWhiteSpace(data.VolumeLabel) ? "" : $" ({data.VolumeLabel})";
            StatusText.Text = $"Análisis {(data.IsPartial ? "parcial" : "completo")} del {data.ScanDate.LocalDateTime:g}{machineSuffix}{volumeSuffix}";

            var view = data.View;
            var nameContains = view.NameContains ?? "";
            _filters = (view.Extension, view.MinimumMiB, view.Before, nameContains);
            NameFilterBox.Text = nameContains;
            ExtensionBox.Text = view.Extension;
            MinimumSizeBox.Text = view.MinimumMiB == 0 ? "" : view.MinimumMiB.ToString(CultureInfo.CurrentCulture);
            BeforeDateBox.SelectedDate = view.Before;
            ExplorerTab.IsEnabled = true;
            RebuildDuplicateGroups();
            ShowCoverage(data.Issues, data.IsPartial, data.Skipped);
            var tab = view.CoverageSelected ? CoverageTab : view.ReviewSelected ? ReviewTab : view.DuplicatesSelected ? DuplicatesTab :
                view.ExplorerSelected ? ExplorerTab : FindingsTab;
            tab.IsSelected = true;
            if (view.SelectedReviewId is { } selectedId)
                ReviewGrid.SelectedItem = ReviewGrid.Items.OfType<ManualReview>()
                    .FirstOrDefault(review => review.File.ElementId == selectedId);
            await OpenIndexedFolderAsync(view.Folder);
            await RememberRecentReportAsync(path, index.Root, data);
        }
        catch (Exception exception) when (IsReportError(exception))
        {
            StatusText.Text = previousStatus;
            var message = exception is FileNotFoundException or DirectoryNotFoundException
                ? "El informe ya no está en esa ubicación. Si lo moviste, búscalo con Abrir análisis. Puedes quitar esta entrada de recientes."
                : exception.Message;
            MessageBox.Show(this, message, "No se pudo abrir el análisis", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetReportBusy(false);
        }
    }

    private void SetReportBusy(bool busy, string? status = null)
    {
        _reportBusy = busy;
        if (status is not null)
            StatusText.Text = status;
        SetScanning(false);
        ProgressBar.IsIndeterminate = busy;
    }

    private async void CompareReports_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy || _scanCancellation is not null)
            return;
        var dialog = new OpenFileDialog
        {
            Title = "Selecciona dos análisis de la misma ubicación",
            Filter = ReportFilter,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true)
            return;
        var paths = dialog.FileNames;
        if (paths.Length != 2)
        {
            MessageBox.Show(this, "Selecciona exactamente dos archivos .eliminity.", "Comparar análisis",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var previousStatus = StatusText.Text;
        SetReportBusy(true, "Preparando comparación…");
        try
        {
            var (comparison, folders) = await Task.Run(() =>
            {
                var comparison = new ScanComparison(ScanReportStore.Open(paths[0]), ScanReportStore.Open(paths[1]));
                return (comparison, comparison.CompareFolders());
            });
            StatusText.Text = previousStatus;
            new ComparisonWindow(comparison, folders) { Owner = this }.ShowDialog();
        }
        catch (Exception exception) when (IsReportError(exception))
        {
            MessageBox.Show(this, exception.Message, "No se pudieron comparar los análisis",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            StatusText.Text = previousStatus;
            SetReportBusy(false);
        }
    }

    private void ShowTotals(string root, int files, long bytes, int findings, int skipped) =>
        SummaryText.Text = $"{files:N0} archivos · {ByteSizeFormatter.Format(bytes)} · {findings:N0} hallazgos · {skipped:N0} omisiones";

    private static bool IsReportError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or ArgumentException or NotSupportedException or FormatException;
}
