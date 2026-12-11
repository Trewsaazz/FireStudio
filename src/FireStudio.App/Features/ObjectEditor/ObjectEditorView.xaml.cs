using System.Windows;
using System.Windows.Controls;

namespace FireStudio.App.Features.ObjectEditor;

public partial class ObjectEditorView : UserControl
{
    public ObjectEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => ApplyViewportMode();
    }

    private void ApplyViewportMode()
    {
        var fill = DataContext is ObjectEditorViewModel { FillsViewport: true };
        FormScroller.VerticalScrollBarVisibility = fill ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        FormHost.MaxWidth = fill ? double.PositiveInfinity : 640;
        FormHost.HorizontalAlignment = fill ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
    }
}
