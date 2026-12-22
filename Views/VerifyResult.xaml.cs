using System;
using System.Windows;
using System.Windows.Input;

using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Services;

namespace HakamiqChdTool.App.Views;

public partial class VerificationResultDialog : Window
{
    public VerificationResultDialog(QueueVerifyView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        InitializeComponent();
        HakamiqChdTool.App.Ui.Shell.WindowBackdrop.ApplyDialog(this);
        AppLanguageService.ApplyToWindow(this);

        ShowOutcome(view.Outcome);
        DataContext = view;
    }

    // Set once in code: the result of an open dialog does not change, and triggers would be built on every opening.
    private void ShowOutcome(QueueVerifyOutcome outcome)
    {
        (string icon, string iconBrush, string textBrush) = outcome switch
        {
            QueueVerifyOutcome.Unconfirmed => ("Icon.Info", "Brush.Accent.Text", "Brush.Text.Primary"),
            QueueVerifyOutcome.Failed => ("Icon.Error", "Brush.Error", "Brush.Error"),
            _ => ("Icon.Success", "Brush.Success", "Brush.Success")
        };
        ResultStatusIcon.Data = (System.Windows.Media.Geometry)FindResource(icon);
        ResultStatusIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, iconBrush);
        ResultStatusValue.SetResourceReference(ForegroundProperty, textBrush);
    }

    /// <summary>The file name becomes selectable once the dialog is visible and the app is idle, before anyone can reach it.</summary>
    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        _ = Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ContextIdle,
            new Action(() => VerifiedFileName.IsTextSelectionEnabled = true));
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseAsConfirmed();
    }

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

    private void CloseAsConfirmed()
    {
        try
        {
            DialogResult = true;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }
}