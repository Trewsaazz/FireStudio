using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FireStudio.App.Features.DatabaseDesigner;

public partial class DatabaseDesignerView : UserControl
{
    private DatabaseDesignerViewModel? _model;
    private Point _panStart;
    private Vector _panOffset;

    public DatabaseDesignerView()
    {
        InitializeComponent();
        Links.RelationshipClicked += SelectRelationship;
        Loaded += (_, _) => Attach(DataContext as DatabaseDesignerViewModel);
        Unloaded += (_, _) => Attach(null);
        DataContextChanged += (_, _) => Attach(DataContext as DatabaseDesignerViewModel);
    }

    private void Attach(DatabaseDesignerViewModel? model)
    {
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelChanged;
            _model.LayoutChanged -= OnLayoutChanged;
        }
        _model = model;
        if (_model is not null)
        {
            _model.PropertyChanged += OnModelChanged;
            _model.LayoutChanged += OnLayoutChanged;
        }
        UpdateSurface();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DatabaseDesignerViewModel.Diagram) or
            nameof(DatabaseDesignerViewModel.SelectedTable) or nameof(DatabaseDesignerViewModel.SelectedRelationship))
            UpdateSurface();
    }

    private void OnLayoutChanged(object? sender, EventArgs args) => UpdateSurface();

    private void SelectRelationship(DiagramRelationship relationship)
    {
        if (_model is not { } model)
            return;
        model.SelectedTable = relationship.Source;
        model.SelectedRelationship = relationship;
    }

    private void UpdateSurface()
    {
        Links.Diagram = _model?.Diagram;
        Links.SelectedTable = _model?.SelectedTable;
        Links.SelectedRelationship = _model?.SelectedRelationship;
        var extent = _model?.Diagram?.Extent() ?? new Size(640, 420);
        Board.Width = extent.Width;
        Board.Height = extent.Height;
        Links.InvalidateVisual();
    }

    private void ChooseTable(object sender, RoutedEventArgs args)
    {
        if (_model is not null && ((FrameworkElement)sender).DataContext is DiagramTable table)
            _model.SelectedTable = table;
    }

    private void MoveTable(object sender, DragDeltaEventArgs args)
    {
        if (_model is null || ((FrameworkElement)sender).DataContext is not DiagramTable table)
            return;
        _model.SelectedTable = table;
        table.X = Math.Max(12, table.X + args.HorizontalChange);
        table.Y = Math.Max(12, table.Y + args.VerticalChange);
        UpdateSurface();
    }

    private void LocateTable(object sender, RoutedEventArgs args)
    {
        if (_model?.SelectedTable is { } table)
        {
            Viewport.ScrollToHorizontalOffset((table.X + DiagramTable.Width / 2) * BoardScale.ScaleX - Viewport.ViewportWidth / 2);
            Viewport.ScrollToVerticalOffset((table.Y + 50) * BoardScale.ScaleY - Viewport.ViewportHeight / 2);
        }
    }

    private void FitDiagram(object sender, RoutedEventArgs args)
    {
        if (Viewport.ViewportWidth <= 0 || Viewport.ViewportHeight <= 0)
            return;
        SetZoom(Math.Min(1, Math.Min(Viewport.ViewportWidth / Board.Width, Viewport.ViewportHeight / Board.Height)));
        Viewport.ScrollToHome();
    }

    private void ZoomOut(object sender, RoutedEventArgs args) =>
        SetZoom(BoardScale.ScaleX / 1.15);

    private void ZoomIn(object sender, RoutedEventArgs args) =>
        SetZoom(BoardScale.ScaleX * 1.15);

    internal void SetZoom(double zoom)
    {
        BoardScale.ScaleX = BoardScale.ScaleY = Math.Clamp(zoom, 0.15, 1.8);
    }

    private void ZoomAtPointer(object sender, MouseWheelEventArgs args)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;
        var pointer = args.GetPosition(Viewport);
        var anchor = new Point((Viewport.HorizontalOffset + pointer.X) / BoardScale.ScaleX,
            (Viewport.VerticalOffset + pointer.Y) / BoardScale.ScaleY);
        SetZoom(BoardScale.ScaleX * (args.Delta > 0 ? 1.12 : 1 / 1.12));
        Viewport.UpdateLayout();
        Viewport.ScrollToHorizontalOffset(anchor.X * BoardScale.ScaleX - pointer.X);
        Viewport.ScrollToVerticalOffset(anchor.Y * BoardScale.ScaleY - pointer.Y);
        args.Handled = true;
    }

    private void PanStart(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Middle)
            return;
        _panStart = args.GetPosition(Viewport);
        _panOffset = new Vector(Viewport.HorizontalOffset, Viewport.VerticalOffset);
        Viewport.CaptureMouse();
        args.Handled = true;
    }

    private void PanMove(object sender, MouseEventArgs args)
    {
        if (!Viewport.IsMouseCaptured || args.MiddleButton != MouseButtonState.Pressed)
            return;
        var delta = args.GetPosition(Viewport) - _panStart;
        Viewport.ScrollToHorizontalOffset(_panOffset.X - delta.X);
        Viewport.ScrollToVerticalOffset(_panOffset.Y - delta.Y);
    }

    private void PanEnd(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton == MouseButton.Middle && Viewport.IsMouseCaptured)
            Viewport.ReleaseMouseCapture();
    }
}
