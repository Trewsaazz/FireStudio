using System.Windows;
using System.Windows.Input;
using FireStudio.App.Commands;
using FireStudio.App.Shell;
using FireStudio.App.Theming;

namespace FireStudio.App;

public partial class MainWindow : Window
{
    private readonly CommandRegistry _commands;

    public MainWindow(ShellViewModel shell, CommandRegistry commands, IThemeService themes)
    {
        InitializeComponent();
        DataContext = shell;

        // AvalonDock takes its colours from a theme object, not from DynamicResource, so it is
        // replaced whenever the palette changes.
        Dock.Theme = themes.DockTheme;
        themes.Changed += (_, _) => Dock.Theme = themes.DockTheme;

        _commands = commands;
        _commands.GesturesChanged += (_, _) => ApplyKeyBindings();
        ApplyKeyBindings();
    }

    // Rebuilds the window's shortcuts from the command registry.
    private void ApplyKeyBindings()
    {
        InputBindings.Clear();

        foreach (var command in _commands.All)
        {
            if (command.Gesture is { } gesture)
                InputBindings.Add(new KeyBinding(command, gesture));
        }
    }
}
