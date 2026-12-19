using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FireStudio.App.Features.SavedQueries;

public partial class SavedQueriesView : UserControl
{
    public SavedQueriesView()
    {
        InitializeComponent();
    }

    private void OnTitlePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is TextBox { DataContext: SavedQueryCardViewModel card } box)
        {
            if (e.Key == Key.Enter)
            {
                card.CommitTitleCommand.Execute(null);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                card.RevertTitleCommand.Execute(null);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }
    }

    private void OnTitleLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: SavedQueryCardViewModel card })
            card.CommitTitleCommand.Execute(null);
    }

    private void OnDescriptionLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: SavedQueryCardViewModel card })
            card.CommitDescriptionCommand.Execute(null);
    }

    private void OnAddTagPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox { DataContext: SavedQueryCardViewModel card })
        {
            card.AddTagCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnParamLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: SavedQueryParameterViewModel param })
            param.CommitCommand.Execute(null);
    }

    private void OnExpandedSqlPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not TextBox box)
            return;

        // Pass wheel events to the outer CardsScroller when the expanded SQL box cannot scroll further.
        var atTop = box.VerticalOffset <= 0 && e.Delta > 0;
        var atBottom = box.VerticalOffset + box.ViewportHeight >= box.ExtentHeight - 0.5 && e.Delta < 0;
        if (box.ExtentHeight <= box.ViewportHeight || atTop || atBottom)
        {
            e.Handled = true;
            CardsScroller.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = MouseWheelEvent,
                Source = sender,
            });
        }
    }
}
