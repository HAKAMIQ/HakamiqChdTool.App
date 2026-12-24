using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Ui.Shell;
using HakamiqChdTool.App.ViewModels;
using Microsoft.Win32;
using System;
using System.Windows;
using System.Windows.Input;

namespace HakamiqChdTool.App.Views;

/// <summary>Finished operations. The list follows new ones while the window is open.</summary>
public partial class HistoryWindow : Window, IHistoryDialogs
{
    public HistoryWindow()
    {
        InitializeComponent();
        WindowBackdrop.ApplyDialog(this);
        AppLanguageService.ApplyToWindow(this);
        EscapeToClose.Attach(this, static () => false);
    }

    internal void Attach(HistoryViewModel viewModel, OperationHistory history)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(history);
        DataContext = viewModel;
        bool pending = false;
        void OnHistoryChanged() => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(async () =>
        {
            // Small files finish faster than the list can be read again; one more read covers them all.
            if (pending)
            {
                return;
            }

            pending = true;
            await System.Threading.Tasks.Task.Delay(500).ConfigureAwait(true);
            pending = false;
            await viewModel.RefreshAsync().ConfigureAwait(true);
        }));

        history.Changed += OnHistoryChanged;
        Closed += (_, _) => history.Changed -= OnHistoryChanged;
        Loaded += async (_, _) => await viewModel.RefreshAsync().ConfigureAwait(true);
    }

    bool IHistoryDialogs.ConfirmClear() => new ClearTaskLogConfirmationDialog(
        ArabicUi.Get("LocHistory_ClearTitle"),
        ArabicUi.Get("LocHistory_ClearBody"),
        ArabicUi.Get("LocHistory_Clear"),
        ArabicUi.Get("LocCommon_Cancel"))
    { Owner = this }.ShowDialog() == true;

    string? IHistoryDialogs.PickReportFile(string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = ArabicUi.Get("LocHistory_Export"),
            Filter = ArabicUi.Get("LocHistory_FileFilter"),
            FileName = suggestedName,
            AddExtension = true,
            OverwritePrompt = true
        };

        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    bool IHistoryDialogs.ShowInFolder(string path) => ExplorerLaunchHelper.TrySelectPathInExplorer(path);

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
            e.Handled = true;
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
