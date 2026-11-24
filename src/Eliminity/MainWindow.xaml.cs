using System.IO;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using Eliminity.Models;
using Eliminity.Services;
using Microsoft.Win32;

namespace Eliminity;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AnalysisItem> _results = [];
    private readonly Dictionary<string, PendingQuery> _pendingQueries = [];
    private CancellationTokenSource? _scanCancellation;

    public MainWindow()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = _results;
        TargetPathBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Elige la carpeta o unidad que quieres analizar" };
        if (dialog.ShowDialog() == true)
            TargetPathBox.Text = dialog.FolderName;
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        var target = TargetPathBox.Text.Trim();
        if (!Directory.Exists(target))
        {
            MessageBox.Show("La carpeta indicada no existe o no está disponible.", "Eliminity", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _results.Clear();
        _scanCancellation = new CancellationTokenSource();
        var inspectDuplicates = DuplicatesCheckBox.IsChecked == true;
        SetScanning(true);
        var progress = new Progress<ScanProgress>(value =>
        {
            StatusText.Text = $"Revisando {value.FilesVisited:N0} archivos · {value.Findings:N0} hallazgos · {value.Skipped:N0} omitidos\n{value.CurrentPath}";
        });

        try
        {
            var scanner = new DirectoryScanner();
            var summary = await Task.Run(() => scanner.ScanAsync(
                target,
                inspectDuplicates,
                progress,
                item => Dispatcher.Invoke(() => _results.Add(item)),
                _scanCancellation.Token));
            SummaryText.Text = $"{summary.FilesVisited:N0} archivos revisados · {summary.BytesVisited / (double)(1L << 30):N2} GB leídos · {summary.Findings:N0} hallazgos · {summary.Skipped:N0} omitidos";
            LocalSummaryText.Text = summary.TopFolders.Count == 0
                ? "Sin archivos legibles para resumir."
                : $"Mayores grupos locales: {string.Join(" · ", summary.TopFolders.Select(folder => $"{folder.Path} ({folder.SizeDisplay})"))}";
            StatusText.Text = "Análisis completado. Los resultados son de solo lectura.";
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
            _scanCancellation.Dispose();
            _scanCancellation = null;
            SetScanning(false);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _scanCancellation?.Cancel();

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is AnalysisItem item)
            Clipboard.SetText(item.Path);
    }

    private void CopyProjectQuery_Click(object sender, RoutedEventArgs e)
    {
        var selected = ResultsGrid.SelectedItems.Cast<AnalysisItem>().ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("Selecciona uno o varios hallazgos antes de crear una consulta.", "Eliminity", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new TextInputDialog("Consulta para un proyecto", "Nombre del proyecto que revisará estas rutas:") { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value))
            return;

        var consultation = new ProjectConsultationService().CreateQuery(dialog.Value.Trim(), selected);
        _pendingQueries[consultation.QueryId] = consultation;
        MessageBox.Show($"Consulta copiada para {selected.Count} elemento(s). Pégala en la sesión de IA del proyecto y luego importa una respuesta JSON por elemento.", "Consulta copiada", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ImportResponse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new TextInputDialog("Importar respuesta", "Pega una respuesta JSON generada a partir de una consulta de Eliminity:", multiline: true) { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value))
            return;

        try
        {
            var imported = new ProjectConsultationService().Import(dialog.Value, _pendingQueries);
            var item = _results.First(result => result.ElementId == imported.ElementId);
            item.ReviewStatus = imported.Dictamen == "necesario" ? "Conservar" : imported.Dictamen;
            item.Evidence = imported.Evidence;
            ResultsGrid.Items.Refresh();
            MessageBox.Show($"Respuesta importada para:\n{item.Path}\n\nEvidencia: {imported.Evidence}", "Respuesta importada", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (JsonException exception)
        {
            MessageBox.Show(exception.Message, "Respuesta no válida", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SetScanning(bool scanning)
    {
        AnalyzeButton.IsEnabled = !scanning;
        StopButton.IsEnabled = scanning;
        ProgressBar.IsIndeterminate = scanning;
        DuplicatesCheckBox.IsEnabled = !scanning;
    }
}
