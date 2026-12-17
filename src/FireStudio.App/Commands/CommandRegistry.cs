using System.ComponentModel;
using System.Windows.Input;

namespace FireStudio.App.Commands;

// Central list of every application command. XAML binds to commands by id: {Binding Commands[view.output]}.
public sealed class CommandRegistry
{
    private readonly Dictionary<string, AppCommand> _commands = new(StringComparer.Ordinal);
    private bool _suppressGesturesChanged;

    // Raised when any command's shortcut changes, so key bindings can be rebuilt.
    public event EventHandler? GesturesChanged;

    public AppCommand this[string id] =>
        _commands.TryGetValue(id, out var command)
            ? command
            : throw new KeyNotFoundException($"Unknown command '{id}'.");

    public IReadOnlyCollection<AppCommand> All => _commands.Values;

    public bool TryGet(string id, out AppCommand command) => _commands.TryGetValue(id, out command!);

    public AppCommand Register(string id, string text, ICommand command, KeyGesture? gesture = null, string? localGestureText = null)
    {
        if (gesture is not null && FindByGesture(gesture) is { } existing)
            throw new InvalidOperationException($"Shortcut {gesture.DisplayString} for '{id}' is already used by '{existing.Id}'.");

        var appCommand = new AppCommand(id, text, command, gesture, localGestureText);
        if (!_commands.TryAdd(id, appCommand))
            throw new InvalidOperationException($"Command '{id}' is already registered.");

        appCommand.PropertyChanged += OnCommandPropertyChanged;
        return appCommand;
    }

    public void ApplyGestures(IReadOnlyDictionary<string, KeyGesture?> gestures)
    {
        var changed = false;
        _suppressGesturesChanged = true;
        try
        {
            foreach (var (id, gesture) in gestures)
            {
                if (_commands.TryGetValue(id, out var command) && !KeyGestures.AreEqual(command.Gesture, gesture))
                {
                    command.Gesture = gesture;
                    changed = true;
                }
            }
        }
        finally
        {
            _suppressGesturesChanged = false;
        }

        if (changed)
            GesturesChanged?.Invoke(this, EventArgs.Empty);
    }

    private AppCommand? FindByGesture(KeyGesture gesture) =>
        _commands.Values.FirstOrDefault(c =>
            c.Gesture is { } g && g.Key == gesture.Key && g.Modifiers == gesture.Modifiers);

    private void OnCommandPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_suppressGesturesChanged && e.PropertyName == nameof(AppCommand.Gesture))
            GesturesChanged?.Invoke(this, EventArgs.Empty);
    }
}
