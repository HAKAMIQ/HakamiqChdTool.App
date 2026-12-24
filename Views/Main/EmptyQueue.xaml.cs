using System.Windows;
using System.Windows.Controls;

namespace HakamiqChdTool.App.Views.Main;

public partial class QueueEmptyStateView : UserControl
{
    public static readonly DependencyProperty OperationModeKeyProperty =
        DependencyProperty.Register(
            nameof(OperationModeKey),
            typeof(string),
            typeof(QueueEmptyStateView),
            new PropertyMetadata("Convert"));

    public QueueEmptyStateView()
    {
        InitializeComponent();
    }

    public string OperationModeKey
    {
        get => (string)GetValue(OperationModeKeyProperty);
        set => SetValue(OperationModeKeyProperty, string.IsNullOrWhiteSpace(value) ? "Convert" : value);
    }

    /// <summary>In a very low window only the instruction stays; the icon and the format list would push it out of view.</summary>
    internal bool IsCompact
    {
        get => EmptyIcon.Visibility == Visibility.Collapsed;
        set
        {
            foreach (UIElement part in new UIElement[] { EmptyIcon, QueueEmptyNote, QueueEmptyConvertFormats })
            {
                if (value)
                {
                    part.Visibility = Visibility.Collapsed;
                }
                else
                {
                    part.ClearValue(VisibilityProperty);
                }
            }
        }
    }
}
