using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FrameForge.App.Localization;
using FrameForge.App.ViewModels;
using FrameForge.Core.Models;
using FrameForge.Media.Export;

namespace FrameForge.App.Views;

public partial class ExportDialog : Window
{
    private readonly MainWorkspaceViewModel _vm = null!;
    private readonly ViewerSide _side;
    private CancellationTokenSource? _cts;

    public ExportDialog()
    {
        InitializeComponent();
    }

    public ExportDialog(MainWorkspaceViewModel vm, ViewerSide side) : this()
    {
        _vm = vm;
        _side = side;

        var slot = _vm.Document.GetSlot(side);
        TxtEncoder.Text = Loc.F("Exp_DetectedEncoder", _vm.HardwareEncoderLabel);
        ChkRangeOnly.IsEnabled = slot.HasValidLoop;
        if (slot.HasValidLoop)
        {
            var len = slot.LoopEnd!.Value - slot.LoopStart!.Value;
            ChkRangeOnly.Content = Loc.F("Exp_RangeOnlyFmt", slot.LoopStart.Value, slot.LoopEnd.Value, len);
            ChkRangeOnly.IsChecked = true;
        }

        if (!_vm.Document.Left.HasMedia || !_vm.Document.Right.HasMedia)
        {
            CmbLayout.SelectedIndex = 0;
            CmbLayout.IsEnabled = false;
        }
    }

    private async void OnStartExport(object? sender, RoutedEventArgs e)
    {
        var format = CmbFormat.SelectedIndex switch
        {
            1 => ExportFormat.Mov,
            2 => ExportFormat.WebM,
            _ => ExportFormat.Mp4
        };
        var ext = format.ToString().ToLowerInvariant();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("Exp_PickerTitle"),
            SuggestedFileName = $"frameforge-export.{ext}",
            DefaultExtension = ext,
            FileTypeChoices = [new FilePickerFileType(ext.ToUpperInvariant()) { Patterns = [$"*.{ext}"] }]
        });
        var destPath = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(destPath)) return;

        var slot = _vm.Document.GetSlot(_side);
        var useRange = ChkRangeOnly.IsChecked == true && slot.HasValidLoop;
        var layout = CmbLayout.SelectedIndex == 1 ? ExportLayoutMode.SideBySideAB : ExportLayoutMode.SingleViewer;

        _cts = new CancellationTokenSource();
        BtnStart.IsEnabled = false;
        TxtStatus.Text = Loc.T("Exp_Rendering");

        try
        {
            var req = new VideoExportRequest(
                Document: _vm.Document,
                PrimarySide: _side,
                DestinationPath: destPath,
                Format: format,
                LayoutMode: layout,
                StartTime: useRange ? slot.LoopStart!.Value : 0,
                EndTime: useRange ? slot.LoopEnd!.Value : slot.Duration,
                PreferHardwareEncoder: ChkHardware.IsChecked == true);

            await _vm.Exporter.ExportAsync(req, pct =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    BarProgress.Value = pct;
                    TxtStatus.Text = Loc.F("Exp_Progress", pct);
                });
            }, _cts.Token);

            TxtStatus.Text = Loc.F("Exp_Done", destPath);
            _vm.StatusBanner = Loc.F("Exp_BannerDone", Path.GetFileName(destPath));
        }
        catch (OperationCanceledException)
        {
            TxtStatus.Text = Loc.T("Exp_Cancelled");
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"Error: {ex.Message}";
        }
        finally
        {
            BtnStart.IsEnabled = true;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            TxtStatus.Text = Loc.T("Exp_Cancelling");
        }
        else
        {
            Close();
        }
    }
}
