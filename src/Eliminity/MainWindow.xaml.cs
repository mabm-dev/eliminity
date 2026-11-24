using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using Eliminity.Models;
using Eliminity.Services;
using Microsoft.Win32;

namespace Eliminity;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AnalysisItem> _results = [];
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
            SummaryText.Text = $"{summary.FilesVisited:N0} archivos revisados · {summary.Findings:N0} hallazgos · {summary.Skipped:N0} omitidos";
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

    private void SetScanning(bool scanning)
    {
        AnalyzeButton.IsEnabled = !scanning;
        StopButton.IsEnabled = scanning;
        ProgressBar.IsIndeterminate = scanning;
        DuplicatesCheckBox.IsEnabled = !scanning;
    }
}
