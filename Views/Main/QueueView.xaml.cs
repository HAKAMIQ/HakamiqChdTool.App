using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;

namespace HakamiqChdTool.App.Views.Main;

public partial class QueueWorkspaceView : UserControl
{
    public static readonly DependencyProperty OperationModeKeyProperty =
        DependencyProperty.Register(
            nameof(OperationModeKey),
            typeof(string),
            typeof(QueueWorkspaceView),
            new PropertyMetadata("Convert"));

    private const double AfterRunGap = 8;
    private const double CompactQueueHeight = 240;

    public QueueWorkspaceView()
    {
        InitializeComponent();
    }

    public event DragEventHandler? WorkspaceFilesDropped;

    public event DragEventHandler? WorkspacePreviewDragOver;

    public event DragEventHandler? WorkspacePreviewDragLeave;

    public event DragEventHandler? WorkspacePreviewDrop;

    public event EventHandler<DataGridRowEventArgs>? TasksLoadingRow;

    public event EventHandler<DataGridRowEventArgs>? TasksUnloadingRow;

    public event ScrollChangedEventHandler? TasksScrollChanged;

    public event MouseButtonEventHandler? TasksPreviewMouseRightButtonDown;

    public event MouseButtonEventHandler? TasksMouseDoubleClick;

    public event SelectionChangedEventHandler? TasksSelectionChanged;

    public event RoutedEventHandler? QueueContextMenuOpened;

    public string OperationModeKey
    {
        get => (string)GetValue(OperationModeKeyProperty);
        set => SetValue(OperationModeKeyProperty, string.IsNullOrWhiteSpace(value) ? "Convert" : value);
    }

    public DataGrid TaskGrid => QueueListSection.TaskGrid;

    public Rectangle DropZoneFrame => DropZoneDashedFrame;

    public Border DropHighlight => DropHighlightOverlay;

    public Border EmptyDropHint => EmptyQueueDropHint;

    public event RoutedEventHandler? RunSummaryDetailsRequested;

    public bool IsRunSummaryVisible => RunSummaryBar.Visibility == Visibility.Visible;

    public void ShowRunSummary(HakamiqChdTool.App.Services.RunSummaryCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        (string icon, string brush) = card.Outcome switch
        {
            HakamiqChdTool.App.Services.RunSummaryOutcome.WithProblems => ("Icon.Error", "Brush.Error"),
            HakamiqChdTool.App.Services.RunSummaryOutcome.Stopped => ("Icon.Warning", "Brush.Warning"),
            _ => ("Icon.Success", "Brush.Success")
        };

        RunSummaryIcon.Data = (System.Windows.Media.Geometry)FindResource(icon);
        RunSummaryIcon.SetResourceReference(Shape.FillProperty, brush);
        RunSummaryTitleText.Text = card.Title;
        RunSummaryMessageText.Text = card.Message;
        RunSummaryBar.Visibility = Visibility.Visible;
        ArrangeCommandBar();
    }

    public void HideRunSummary()
    {
        RunSummaryBar.Visibility = Visibility.Collapsed;
        ArrangeCommandBar();
    }

    /// <summary>What to do after this run; picked per run and never saved.</summary>
    public HakamiqChdTool.App.Services.Power.AfterRunAction SelectedAfterRunAction =>
        (AfterRunComboBox.SelectedItem as ComboBoxItem)?.Tag is string tag
        && Enum.TryParse(tag, out HakamiqChdTool.App.Services.Power.AfterRunAction action)
            ? action
            : HakamiqChdTool.App.Services.Power.AfterRunAction.None;

    /// <summary>In a narrow window the "when done" choice moves above the buttons instead of being cut off.</summary>
    private void CommandBar_SizeChanged(object sender, SizeChangedEventArgs e) => ArrangeCommandBar();

    private void ArrangeCommandBar()
    {
        // The cluster is the choice plus its information mark, so the width it needs
        // includes the mark; measuring the box alone would stack a row too late.
        double markWidth = double.IsNaN(AfterRunInfoButton.Width) ? 0 : AfterRunInfoButton.Width;
        double afterRunWidth = AfterRunComboBox.Width + markWidth + AfterRunInfoButton.Margin.Left;
        bool stacked = CommandBar.ActualWidth < afterRunWidth + QueueCommands.DesiredSize.Width + AfterRunGap;

        // A narrow window is also a low one. While the result of a finished run shows, the list needs the room more than the
        // choice for the next run and the counts, which the footer shows too.
        RunSummaryMessageText.Visibility = stacked ? Visibility.Collapsed : Visibility.Visible;
        RunSummaryBar.SetResourceReference(Border.PaddingProperty, stacked ? "Inset.8.4" : "Inset.12.8");
        AfterRunCluster.Visibility = stacked && IsRunSummaryVisible ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetRow(QueueCommands, stacked ? 1 : 0);
        Grid.SetColumnSpan(AfterRunCluster, stacked ? 2 : 1);
        AfterRunCluster.Margin = stacked ? new Thickness(0, 0, 0, AfterRunGap) : default;
    }

    private void QueueHostSurface_SizeChanged(object sender, SizeChangedEventArgs e) =>
        EmptyState.IsCompact = e.NewSize.Height < CompactQueueHeight;

    public void ResetAfterRunAction() => AfterRunComboBox.SelectedIndex = 0;

    private void RunSummaryDetailsButton_Click(object sender, RoutedEventArgs e) =>
        RunSummaryDetailsRequested?.Invoke(this, e);

    private void RunSummaryCloseButton_Click(object sender, RoutedEventArgs e) => HideRunSummary();

    private void ForwardWorkspaceDrop(object sender, DragEventArgs e) =>
        WorkspaceFilesDropped?.Invoke(sender, e);

    private void ForwardWorkspacePreviewDragOver(object sender, DragEventArgs e) =>
        WorkspacePreviewDragOver?.Invoke(sender, e);

    private void ForwardWorkspacePreviewDragLeave(object sender, DragEventArgs e) =>
        WorkspacePreviewDragLeave?.Invoke(sender, e);

    private void ForwardWorkspacePreviewDrop(object sender, DragEventArgs e) =>
        WorkspacePreviewDrop?.Invoke(sender, e);

    private void ForwardTasksLoadingRow(object? sender, DataGridRowEventArgs e) =>
        TasksLoadingRow?.Invoke(sender, e);

    private void ForwardTasksUnloadingRow(object sender, DataGridRowEventArgs e) =>
        TasksUnloadingRow?.Invoke(sender, e);

    private void ForwardTasksScrollChanged(object sender, ScrollChangedEventArgs e) =>
        TasksScrollChanged?.Invoke(sender, e);

    private void ForwardTasksPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e) =>
        TasksPreviewMouseRightButtonDown?.Invoke(sender, e);

    private void ForwardTasksMouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        TasksMouseDoubleClick?.Invoke(sender, e);

    private void ForwardTasksSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        TasksSelectionChanged?.Invoke(sender, e);

    private void ForwardQueueContextMenuOpened(object sender, RoutedEventArgs e) =>
        QueueContextMenuOpened?.Invoke(sender, e);
}
