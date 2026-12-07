using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Presentation;
using Microsoft.Win32;

namespace AudioConverter.App;

public partial class MainWindow : Window
{
    public static readonly RoutedUICommand ChooseFileCommand = new("Choose audio file…", "ChooseFile", typeof(MainWindow));

    private readonly MainViewModel _viewModel;
    private readonly string? _startupFile;
    private string? _lastBrowseFolder;
    private bool _closeAfterCancel;

    public MainWindow(MainViewModel viewModel, string? startupFile)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _startupFile = startupFile;
        DataContext = viewModel;

        // Routed commands are only re-queried on input events; refresh them whenever the state changes.
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.CanChangeInput) or nameof(MainViewModel.State))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        };
        Loaded += OnLoaded;
        Activated += (_, _) => _viewModel.RefreshPreview();
        Closing += OnClosing;

        PreviewDragEnter += OnDragOver;
        PreviewDragOver += OnDragOver;
        PreviewDragLeave += (_, _) => HideDropFeedback();
        PreviewDrop += OnDrop;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync();
        if (!string.IsNullOrWhiteSpace(_startupFile))
        {
            await _viewModel.SelectInputAsync([_startupFile]);
        }

        ChooseFileButton.Focus();
    }

    // ---- File and folder selection ---------------------------------------------------------------------------------

    private void ChooseFile_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _viewModel?.CanChangeInput == true;

    private async void ChooseFile_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose an audio file",
            Filter = FormatCatalog.OpenFileDialogFilter,
            Multiselect = false,
            CheckFileExists = true,
            InitialDirectory = _lastBrowseFolder ?? Path.GetDirectoryName(_viewModel.InputPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        if (dialog.ShowDialog(this) == true)
        {
            _lastBrowseFolder = Path.GetDirectoryName(dialog.FileName);
            await _viewModel.SelectInputAsync([dialog.FileName]);
        }
    }

    private void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose where to save the converted file",
            Multiselect = false,
            InitialDirectory = Directory.Exists(_viewModel.DestinationFolder) ? _viewModel.DestinationFolder : null,
        };
        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.SetDestinationFolder(dialog.FolderName);
        }
    }

    // ---- Drag and drop ---------------------------------------------------------------------------------------------

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!_viewModel.CanChangeInput || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            ShowDropFeedback(_viewModel.IsBusy ? "Wait for the current conversion to finish." : "Only files can be dropped here.", accepted: false);
            return;
        }

        var paths = e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];
        e.Effects = DragDropEffects.Copy;
        if (paths.Length == 1 && !Directory.Exists(paths[0]))
        {
            ShowDropFeedback($"Drop to select “{Path.GetFileName(paths[0])}”", accepted: true);
        }
        else
        {
            ShowDropFeedback("Audio Converter accepts one audio file at a time.", accepted: false);
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HideDropFeedback();
        if (!_viewModel.CanChangeInput || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            return;
        }

        Activate();
        await _viewModel.SelectInputAsync(paths);
    }

    private void ShowDropFeedback(string text, bool accepted)
    {
        DropOverlayText.Text = text;
        DropOverlay.Visibility = Visibility.Visible;
        DropZoneOutline.SetResourceReference(Shape_StrokeProperty, accepted ? "AccentFillColorDefaultBrush" : "SystemFillColorCautionBrush");
        DropZoneOutline.StrokeThickness = 2.5;
    }

    private void HideDropFeedback()
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        DropZoneOutline.SetResourceReference(Shape_StrokeProperty, "ControlStrongStrokeColorDefaultBrush");
        DropZoneOutline.StrokeThickness = 1.5;
    }

    private static DependencyProperty Shape_StrokeProperty => System.Windows.Shapes.Shape.StrokeProperty;

    // ---- Misc ------------------------------------------------------------------------------------------------------

    private void CopyDetails_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_viewModel.ErrorDetails))
        {
            return;
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(_viewModel.ErrorDetails, copy: true);
                return;
            }
            catch (COMException)
            {
                Thread.Sleep(50); // Clipboard briefly locked by another app.
            }
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_viewModel.IsBusy)
        {
            return;
        }

        e.Cancel = true;
        if (_closeAfterCancel)
        {
            return; // Already canceling; the window closes when that finishes.
        }

        var answer = MessageBox.Show(
            this,
            "A conversion is in progress. Cancel it and close Audio Converter?\n\nThe partial file will be removed.",
            "Audio Converter",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes || !_viewModel.IsBusy)
        {
            if (!_viewModel.IsBusy && answer == MessageBoxResult.Yes)
            {
                Close();
            }

            return;
        }

        _closeAfterCancel = true;
        await _viewModel.CancelConversionAsync(); // Returns after cleanup and once the state has left Converting/Canceling.
        Close();
    }
}
