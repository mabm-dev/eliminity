using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Eliminity.Models;
using Eliminity.Services;
using Microsoft.Win32;

namespace Eliminity;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AnalysisItem> _results = [];
    private readonly ICollectionView _resultsView;
    private readonly Dictionary<string, PendingQuery> _pendingQueries = [];
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _fileSearchCancellation;
    private ScanIndex? _scanIndex;
    private string? _explorerPath;
    private (string Extension, double MinimumMiB, DateTime? Before, string NameContains) _filters = ("", 0, null, "");
    private readonly Dictionary<string, Dictionary<string, ImportedAssessment>> _reviews = [];
    private DataGrid ActiveFilesGrid => ResultsTabs.SelectedItem switch
    {
        var tab when tab == ExplorerTab => IndexedFilesGrid,
        var tab when tab == DuplicatesTab => DuplicateFilesGrid,
        var tab when tab == ReviewTab => ReviewGrid,
        _ => ResultsGrid
    };

    public MainWindow()
    {
        InitializeComponent();
        MachineBadgeText.Text = $"Equipo: {Environment.MachineName}";
        _resultsView = CollectionViewSource.GetDefaultView(_results);
        _resultsView.Filter = FilterFinding;
        ResultsGrid.ItemsSource = _resultsView;
        DuplicateMinimumBox.Text = DirectoryScanner.DefaultDuplicateMiB.ToString(CultureInfo.CurrentCulture);
        RebuildDuplicateGroups();
        HomeTab.IsSelected = true;
        Loaded += async (_, _) =>
        {
            RefreshDrives();
            await LoadRecentReportsAsync();
        };
        Closing += MainWindow_Closing;
        TargetPathBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs args)
    {
        if (_reportBusy)
        {
            args.Cancel = true;
            return;
        }
        if (_scanCancellation is not null)
        {
            var stop = MessageBox.Show(this,
                "Hay un análisis en curso. ¿Quieres detenerlo y cerrar Eliminity?",
                "Análisis en curso", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (stop != MessageBoxResult.Yes)
            {
                args.Cancel = true;
                return;
            }
            _scanCancellation.Cancel();
        }
        if (!ConfirmDiscardUnsavedChanges())
        {
            args.Cancel = true;
            return;
        }
        _fileSearchCancellation?.Cancel();
    }

    private async void ResultsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, ResultsTabs))
            return;
        if (AppsTab.IsSelected)
            await EnsureInstalledAppsLoadedAsync();
    }

    private bool FilterFinding(object obj)
    {
        if (obj is not AnalysisItem item)
            return false;
        var typeFilter = (FindingsTypeBox?.SelectedItem as ComboBoxItem)?.Content as string;
        if (!string.IsNullOrEmpty(typeFilter) && typeFilter != "Todos" &&
            !string.Equals(item.Finding, typeFilter, StringComparison.OrdinalIgnoreCase))
            return false;

        var query = FindingsSearchBox?.Text.Trim() ?? "";
        if (query.Length > 0 && !item.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private void FindingsFilter_Changed(object sender, RoutedEventArgs e) => UpdateFindingsFilter();

    private void UpdateFindingsFilter()
    {
        if (_resultsView is null || FindingsFilterStatusText is null)
            return;
        _resultsView.Refresh();
        var visible = _resultsView.Cast<object>().Count();
        FindingsFilterStatusText.Text = visible == _results.Count
            ? (_results.Count == 0 ? "" : $"{_results.Count:N0} hallazgos")
            : $"Mostrando {visible:N0} de {_results.Count:N0} hallazgos";
    }

    private void FileGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && SelectedFile is { } item)
        {
            TryCopyToClipboard(item.Path);
            e.Handled = true;
        }
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Elige la carpeta o unidad que quieres analizar" };
        if (dialog.ShowDialog() == true)
            TargetPathBox.Text = dialog.FolderName;
    }

    private async void TargetPathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await AnalyzeAsync(false);
    }

    private async void FilterBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await ApplyFiltersAsync();
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e) => await AnalyzeAsync(false);

    private async void Duplicates_Click(object sender, RoutedEventArgs e) => await AnalyzeAsync(true);

    private async void ExploreFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FolderSummaryBox.SelectedItem is FolderUsage folder)
        {
            ExplorerTab.IsSelected = true;
            await OpenIndexedFolderAsync(folder.Path);
        }
    }

    private async void OpenIndexedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (IndexedFoldersGrid.SelectedItem is FolderUsage folder)
            await OpenIndexedFolderAsync(folder.Path);
    }

    private async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_scanIndex is { } index && _explorerPath is { } path && path != index.Root &&
            Path.GetDirectoryName(path) is { } parent)
            await OpenIndexedFolderAsync(parent);
    }

    private async Task OpenIndexedFolderAsync(string path)
    {
        if (_scanIndex is not { } index || !index.ContainsFolder(path))
            return;

        _explorerPath = path;
        ExplorerPathText.Text = path;
        UpButton.IsEnabled = path != index.Root;
        UpdateExplorerDuplicatesButton();
        IndexedFoldersGrid.ItemsSource = index.GetChildren(path).ToArray();
        await RefreshIndexedFilesAsync();
    }

    private void UpdateExplorerDuplicatesButton()
    {
        if (ExplorerDuplicatesButton is null)
            return;
        var idle = _scanCancellation is null && !_reportBusy && !_recentBusy;
        ExplorerDuplicatesButton.IsEnabled = idle && _scanIndex is not null &&
            _explorerPath is not null && !DirectoryScanner.IsAtDriveRoot(_explorerPath);
    }

    private async void Filter_Click(object sender, RoutedEventArgs e) => await ApplyFiltersAsync();

    private async Task ApplyFiltersAsync()
    {
        var extension = ExtensionBox.Text.Trim().TrimStart('.');
        if (ExtensionBox.Text.Trim().Length > 0 && (extension.Length == 0 || extension.Contains('.') ||
            extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            FileFilterStatusText.Text = "Escribe una extensión como mp4 o .mp4.";
            return;
        }

        var minimum = MinimumSizeBox.Text.Trim();
        double minimumMiB = 0;
        if (minimum.Length > 0 &&
            (!double.TryParse(minimum, NumberStyles.Float, CultureInfo.CurrentCulture, out minimumMiB) ||
             !double.IsFinite(minimumMiB) || minimumMiB < 0))
        {
            FileFilterStatusText.Text = "Escribe un tamaño mínimo válido en MiB.";
            return;
        }
        if (BeforeDateBox.Text.Trim().Length > 0 && BeforeDateBox.SelectedDate is null)
        {
            FileFilterStatusText.Text = "Selecciona una fecha válida.";
            return;
        }
        var nameContains = NameFilterBox.Text.Trim();
        _filters = (extension.Length == 0 ? "" : "." + extension, minimumMiB, BeforeDateBox.SelectedDate, nameContains);
        await RefreshIndexedFilesAsync();
    }

    private async void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        NameFilterBox.Clear();
        ExtensionBox.Clear();
        MinimumSizeBox.Clear();
        BeforeDateBox.SelectedDate = null;
        BeforeDateBox.Text = "";
        _filters = ("", 0, null, "");
        await RefreshIndexedFilesAsync();
    }

    private async Task RefreshIndexedFilesAsync()
    {
        if (_scanIndex is not { } index || _explorerPath is not { } path)
            return;
        _fileSearchCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _fileSearchCancellation = cancellation;
        IndexedFilesGrid.ItemsSource = null;
        FileFilterStatusText.Text = "Filtrando archivos del recorrido…";
        var (extension, minimumMiB, before, nameContains) = _filters;
        try
        {
            var result = await Task.Run(() => index.Search(path, extension, minimumMiB, before, cancellation.Token, nameContains));
            if (_fileSearchCancellation != cancellation)
                return;
            foreach (var row in result.Files)
                ApplyReview(row);
            IndexedFilesGrid.ItemsSource = result.Files;
            FileFilterStatusText.Text = result.Matches > result.Files.Count
                ? $"{result.Matches:N0} coincidencias en esta carpeta y sus subcarpetas · se muestran las {result.Files.Count:N0} de mayor tamaño."
                : $"{result.Matches:N0} coincidencias en esta carpeta y sus subcarpetas.";
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_fileSearchCancellation == cancellation)
                _fileSearchCancellation = null;
        }
    }

    private void FolderSummary_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (ExploreFolderButton is { } button)
            button.IsEnabled = _scanCancellation is null && !_reportBusy && FolderSummaryBox.SelectedItem is FolderUsage;
    }

    private bool TryParseMinimumDuplicateBytes(out long minimumDuplicateBytes)
    {
        if (!decimal.TryParse(DuplicateMinimumBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture,
                out var minimum) || minimum < 0 || minimum > int.MaxValue)
        {
            MessageBox.Show(this, "Introduce un tamaño mínimo válido en MiB. Usa 0 para incluir todos los tamaños.",
                "Eliminity", MessageBoxButton.OK, MessageBoxImage.Information);
            minimumDuplicateBytes = 0;
            return false;
        }
        minimumDuplicateBytes = (long)Math.Ceiling(minimum * 1048576m);
        return true;
    }

    private async Task AnalyzeAsync(bool inspectDuplicates)
    {
        if (_scanCancellation is not null || _reportBusy)
            return;

        var target = TargetPathBox.Text.Trim();
        if (!Directory.Exists(target))
        {
            MessageBox.Show("La carpeta indicada no existe o no está disponible.", "Eliminity", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        long minimumDuplicateBytes = 0;
        if (inspectDuplicates && !TryParseMinimumDuplicateBytes(out minimumDuplicateBytes))
            return;
        if (inspectDuplicates && DirectoryScanner.IsAtDriveRoot(target))
        {
            MessageBox.Show("Elige una subcarpeta para buscar duplicados.",
                "Eliminity", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!ConfirmDiscardUnsavedChanges())
            return;

        _results.Clear();
        UpdateFindingsFilter();
        _pendingQueries.Clear();
        _reviews.Clear();
        _manualReviews.Clear();
        _sessionDirty = false;
        RefreshReviewList();
        RebuildDuplicateGroups();
        _fileSearchCancellation?.Cancel();
        _fileSearchCancellation = null;
        _scanIndex = null;
        _scanDate = DateTimeOffset.Now;
        _scanMachineName = Environment.MachineName;
        _scanVolumeLabel = DriveInventoryService.GetVolumeLabel(target);
        _scanIsPartial = true;
        _lastProgress = null;
        _scanIssues = null;
        CoverageGrid.ItemsSource = null;
        CoverageStatusText.Text = "Las rutas pendientes y las omisiones aparecerán al terminar o detener el análisis.";
        ExplorerTab.IsEnabled = false;
        FindingsTab.IsSelected = true;
        IndexedFilesGrid.ItemsSource = null;
        IndexedFoldersGrid.ItemsSource = null;
        FolderSummaryBox.ItemsSource = null;
        SummaryText.Text = "";
        LocalSummaryText.Text = "Resumen parcial · calculando tamaños por carpeta…";
        StatusText.Text = "Explorando metadatos…";
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        SetScanning(true);
        var index = new ScanIndex(target);
        var findings = new ConcurrentQueue<AnalysisItem>();
        var issues = new List<ScanIssue>();
        ScanProgress? finalProgress = null;

        void ShowFindings()
        {
            var added = false;
            while (findings.TryDequeue(out var item))
            {
                ApplyReview(item);
                _results.Add(item);
                added = true;
            }
            if (added)
                UpdateFindingsFilter();
        }

        void ApplyProgressSnapshot(ScanProgress value, bool updateStatus)
        {
            _lastProgress = value;
            ShowFindings();
            if (updateStatus)
            {
                var phase = value.CheckingDuplicates ? "Comparando duplicados" : "Explorando metadatos";
                StatusText.Text = $"{phase} · {value.CurrentPath}";
            }
            ShowTotals(target, value.FilesVisited, value.BytesVisited, value.Findings, value.Skipped);
            var selectedPath = FolderSummaryBox.SelectedValue;
            var folders = value.TopFolders;
            FolderSummaryBox.ItemsSource = folders;
            FolderSummaryBox.SelectedValue = selectedPath;
            if (FolderSummaryBox.SelectedIndex < 0 && folders.Count > 0)
                FolderSummaryBox.SelectedIndex = 0;
        }

        var progress = new Progress<ScanProgress>(value =>
        {
            if (_scanCancellation != cancellation)
                return;
            ApplyProgressSnapshot(value, updateStatus: true);
        });

        try
        {
            var scanner = new DirectoryScanner();
            await Task.Run(() => scanner.ScanAsync(
                target,
                inspectDuplicates,
                progress,
                findings.Enqueue,
                cancellation.Token,
                index,
                minimumDuplicateBytes,
                issues.Add,
                snapshot => finalProgress = snapshot));
            _scanIsPartial = false;
            StatusText.Text = "Análisis completado.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Análisis detenido. Los resultados mostrados son parciales.";
        }
        catch (Exception exception)
        {
            StatusText.Text = "El análisis se detuvo por un error. Los resultados mostrados son parciales.";
            MessageBox.Show(
                $"Eliminity no pudo continuar el análisis.\n\n{exception.Message}",
                "Error durante el análisis",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (finalProgress is { } final)
                ApplyProgressSnapshot(final, updateStatus: false);
            else
                ShowFindings();

            LocalSummaryText.Text = _scanIsPartial
                ? "Resumen parcial por subcarpeta."
                : FolderSummaryBox.HasItems
                    ? "Subcarpetas principales por tamaño contabilizado."
                    : "No hay subcarpetas con archivos contabilizados.";

            _scanCancellation = null;
            _scanIndex = index;
            ShowCoverage(issues.ToArray(), _scanIsPartial, _lastProgress?.Skipped ?? 0);
            ExplorerTab.IsEnabled = true;
            RebuildDuplicateGroups();
            if (inspectDuplicates)
                DuplicatesTab.IsSelected = true;
            SetScanning(false);
            await OpenIndexedFolderAsync(target);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _scanCancellation?.Cancel();

    private bool TryCopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            MessageBox.Show(this,
                "No se pudo acceder al portapapeles de Windows en este momento. Inténtalo de nuevo.",
                "Portapapeles ocupado", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFile is { } item)
            TryCopyToClipboard(item.Path);
    }

    private void CopyProjectQuery_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy)
            return;
        var selected = ActiveFilesGrid.SelectedItems.Cast<object>()
            .Select(GetSelectedFile)
            .OfType<AnalysisItem>()
            .DistinctBy(file => file.ElementId)
            .ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("Selecciona uno o varios hallazgos antes de crear una consulta.", "Eliminity", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new TextInputDialog("Consulta para un proyecto", "Nombre del proyecto que revisará estas rutas:") { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value))
            return;

        var machine = _scanMachineName ?? Environment.MachineName;
        var (consultation, promptText) = new ProjectConsultationService().CreateQuery(dialog.Value.Trim(), selected, machine);
        if (!TryCopyToClipboard(promptText))
            return;

        _pendingQueries[consultation.QueryId] = consultation;
        _sessionDirty = true;
        MessageBox.Show(
            $"Consulta copiada para {selected.Count} elemento(s). Pégala en la sesión de IA del proyecto y luego importa la respuesta JSON (un objeto o un array).",
            "Consulta copiada", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ImportResponse_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy)
            return;
        var dialog = new TextInputDialog(
            "Importar respuesta",
            "Pega la respuesta JSON (un objeto o un array de objetos) generada a partir de una consulta de Eliminity:",
            multiline: true) { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value))
            return;

        try
        {
            var importedList = new ProjectConsultationService().ImportMany(dialog.Value, _pendingQueries);
            var previewLines = importedList.Take(10).Select(assessment =>
            {
                var matched = _pendingQueries[assessment.QueryId].Items.First(result => result.ElementId == assessment.ElementId);
                return $"• [{assessment.Project}] {assessment.Dictamen}\n  {matched.Path}\n  Evidencia: {assessment.Evidence}";
            }).ToList();
            if (importedList.Count > 10)
                previewLines.Add($"… y {importedList.Count - 10} elemento(s) más.");

            var confirm = MessageBox.Show(this,
                $"Se van a asociar {importedList.Count} valoración(es):\n\n{string.Join("\n\n", previewLines)}\n\n¿Confirmas la importación?",
                "Confirmar importación", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (confirm != MessageBoxResult.Yes)
                return;

            var now = DateTimeOffset.Now;
            var touchedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var imported in importedList)
            {
                imported.ReviewedAt = now;
                RecordReview(imported);
                touchedIds.Add(imported.ElementId);
            }
            _sessionDirty = true;

            foreach (var row in _results.Concat(IndexedFilesGrid.Items.OfType<AnalysisItem>()))
                if (touchedIds.Contains(row.ElementId))
                    ApplyReview(row);
            RebuildDuplicateGroups();
            RefreshReviewList();
            MessageBox.Show(this,
                $"Se importaron {importedList.Count} valoración(es) correctamente.",
                "Respuesta importada", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (JsonException exception)
        {
            MessageBox.Show(this, exception.Message, "Respuesta no válida", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ApplyReview(AnalysisItem item)
    {
        item.ManualStatus = _manualReviews.TryGetValue(item.ElementId, out var manual) ? manual.Status : null;
        if (!_reviews.TryGetValue(item.ElementId, out var projects))
        {
            item.ReviewStatus = "Sin revisar";
            item.Evidence = null;
            return;
        }
        var assessment = PreferredReview(projects.Values);
        item.ReviewStatus = assessment.Dictamen == "necesario" ? "Conservar" : assessment.Dictamen;
        item.Evidence = assessment.Evidence;
    }

    private void SetScanning(bool scanning)
    {
        var idle = !scanning && !_reportBusy && !_recentBusy;
        AnalyzeButton.IsEnabled = idle;
        StopButton.IsEnabled = scanning;
        ProgressBar.IsIndeterminate = scanning;
        DuplicatesButton.IsEnabled = idle;
        DuplicateMinimumBox.IsEnabled = idle;
        DrivesBox.IsEnabled = idle;
        RefreshDrivesButton.IsEnabled = idle;
        ChooseFolderButton.IsEnabled = idle;
        TargetPathBox.IsEnabled = idle;
        FolderSummaryBox.IsEnabled = idle;
        ExploreFolderButton.IsEnabled = idle && FolderSummaryBox.SelectedItem is FolderUsage;
        SaveReportButton.IsEnabled = idle && _scanIndex is not null;
        OpenReportButton.IsEnabled = idle;
        CompareReportsButton.IsEnabled = idle;
        UpdateExplorerDuplicatesButton();
        UpdateRecentButtons();
    }
}
