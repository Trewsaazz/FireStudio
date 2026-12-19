using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FireStudio.App.Theming;

namespace FireStudio.App.Features.Launcher;

public partial class LauncherWindow : Window
{
    private readonly LauncherViewModel _viewModel;
    private bool _completed;

    public LauncherWindow(LauncherViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        _viewModel.Completed += OnCompleted;
    }

    public LauncherResult Result { get; private set; } = new(LauncherActionKind.OpenMainWindow);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        PlayEntrance(BrandColumn, BrandShift, delayMs: 0);
        PlayEntrance(ActionsColumn, ActionsShift, delayMs: 40);

        if (_viewModel.HasRecent)
            RecentList.Focus();
        else
            NewConnectionButton.Focus();
    }

    private static void PlayEntrance(FrameworkElement element, TranslateTransform shift, int delayMs)
    {
        if (!MotionSettings.Current.Plays(MotionTier.Entrance))
        {
            element.Opacity = 1;
            shift.Y = 0;
            return;
        }

        element.Opacity = 0;
        shift.Y = 8;

        var begin = TimeSpan.FromMilliseconds(delayMs);
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Scaled(MotionTokens.Dialog))
        {
            BeginTime = begin,
            EasingFunction = MotionTokens.EmphasizedDecelerate,
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, Motion.Scaled(MotionTokens.Dialog))
        {
            BeginTime = begin,
            EasingFunction = MotionTokens.EmphasizedDecelerate,
        });
    }

    private void OnCompleted(object? sender, LauncherResult result)
    {
        if (_completed)
            return;

        _completed = true;
        Result = result;
        if (IsVisible)
        {
            try
            {
                DialogResult = result.Kind != LauncherActionKind.OpenMainWindow;
            }
            catch (InvalidOperationException)
            {
                // Shown modelessly (e.g. in tests).
            }
        }
        Close();
    }

    private void OnChromeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source && !IsInteractive(source))
            DragMove();
    }

    private static bool IsInteractive(DependencyObject source)
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Button or ListBoxItem)
                return true;
        }

        return false;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                _viewModel.Dismiss();
                e.Handled = true;
                break;
            case Key.Down:
                _viewModel.MoveSelection(1);
                RecentList.ScrollIntoView(_viewModel.SelectedRecent);
                e.Handled = true;
                break;
            case Key.Up:
                _viewModel.MoveSelection(-1);
                RecentList.ScrollIntoView(_viewModel.SelectedRecent);
                e.Handled = true;
                break;
            case Key.Enter when Keyboard.FocusedElement is not Button:
                _viewModel.ChooseSelected();
                e.Handled = true;
                break;
        }
    }

    private void OnNewConnectionClick(object sender, RoutedEventArgs e) => _viewModel.ChooseNewConnection();

    private void OnOpenFileClick(object sender, RoutedEventArgs e) => _viewModel.ChooseOpenFile();

    private void OnCloseClick(object sender, RoutedEventArgs e) => _viewModel.Dismiss();

    private void OnRecentDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.SelectedRecent is not null)
            _viewModel.ChooseSelected();
    }
}
