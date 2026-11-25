using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Eliminity.Models;

namespace Eliminity;

public partial class MainWindow
{
    private readonly Dictionary<string, ManualReview> _manualReviews = [];
    private bool _manualReviewsDirty;

    private AnalysisItem? SelectedFile => GetSelectedFile(ActiveFilesGrid.SelectedItem);

    private static AnalysisItem? GetSelectedFile(object? row) => row switch
    {
        AnalysisItem file => file,
        ManualReview review => review.File,
        _ => null
    };

    private void MarkReview_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy)
            return;
        var selection = ActiveFilesGrid.SelectedItems.Cast<object>()
            .Select(GetSelectedFile).OfType<AnalysisItem>().DistinctBy(file => file.ElementId).ToArray();
        if (selection.Length == 0)
        {
            MessageBox.Show(this, "Selecciona uno o varios archivos.", "Lista de revisión");
            return;
        }

        var single = selection.Length == 1;
        var previous = single ? _manualReviews.GetValueOrDefault(selection[0].ElementId) : null;
        var states = new ComboBox
        {
            ItemsSource = Enum.GetValues<ManualReviewStatus>()
                .Select(status => new { Status = status, Label = AnalysisItem.DisplayManualStatus(status) }),
            DisplayMemberPath = "Label",
            SelectedValuePath = "Status",
            SelectedValue = previous?.Status ?? ManualReviewStatus.Pending,
            Margin = new Thickness(0, 0, 0, 12)
        };
        var notes = new TextBox
        {
            Text = previous?.Note ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 95,
            MaxLength = 4000
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = single ? selection[0].Path : $"{selection.Length:N0} archivos seleccionados",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        panel.Children.Add(new Label { Content = "Estado", Target = states });
        panel.Children.Add(states);
        panel.Children.Add(new Label
        {
            Content = single ? "Nota" : "Nota común (en blanco conserva las notas existentes)",
            Target = notes
        });
        panel.Children.Add(notes);

        var dialog = new Window
        {
            Owner = this,
            Title = "Marcar revisión",
            Width = 570,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 530,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var accept = new Button { Content = "Aplicar", IsDefault = true };
        accept.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(accept);
        actions.Children.Add(new Button { Content = "Cancelar", IsCancel = true });
        panel.Children.Add(actions);
        if (dialog.ShowDialog() != true || states.SelectedValue is not ManualReviewStatus status)
            return;

        foreach (var file in selection)
        {
            var note = !single && string.IsNullOrWhiteSpace(notes.Text)
                ? _manualReviews.GetValueOrDefault(file.ElementId)?.Note ?? ""
                : notes.Text.Trim();
            _manualReviews[file.ElementId] = new ManualReview(file, status, note);
        }
        _manualReviewsDirty = true;
        foreach (var row in _results.Concat(IndexedFilesGrid.Items.OfType<AnalysisItem>()))
            ApplyReview(row);
        ResultsGrid.Items.Refresh();
        IndexedFilesGrid.Items.Refresh();
        RebuildDuplicateGroups();
        RefreshReviewList();
    }

    private void RefreshReviewList()
    {
        var selectedId = (ReviewGrid.SelectedItem as ManualReview)?.File.ElementId;
        var rows = _manualReviews.Values.OrderBy(review => review.Status)
            .ThenBy(review => review.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var review in rows)
            ApplyReview(review.File);
        ReviewGrid.ItemsSource = rows;
        ReviewGrid.SelectedItem = rows.FirstOrDefault(review => review.File.ElementId == selectedId);
    }

    private bool ConfirmDiscardManualChanges() => !_manualReviewsDirty ||
        MessageBox.Show(this, "Hay cambios en la lista de revisión sin guardar. ¿Quieres descartarlos?",
            "Lista de revisión", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void OpenFileLocation_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFile is not { } file)
        {
            MessageBox.Show(this, "Selecciona un archivo.", "Abrir ubicación");
            return;
        }

        try
        {
            var folder = Path.GetDirectoryName(file.Path);
            if (folder is null || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            {
                MessageBox.Show(this, "La ubicación del archivo no está disponible.", "Abrir ubicación");
                return;
            }
            var explorer = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                UseShellExecute = false
            };
            explorer.ArgumentList.Add(folder);
            using var process = Process.Start(explorer);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, exception.Message, "No se pudo abrir la ubicación", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
