using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;

namespace FireStudio.App.Commands;

public enum KeymapPreset
{
    FireStudio,
    IbExpert,
    VsCode,
}

// Value-equated map of command id -> invariant shortcut string (null means explicitly unbound).
[JsonConverter(typeof(ShortcutOverridesJsonConverter))]
public sealed class ShortcutOverrides : IReadOnlyDictionary<string, string?>, IEquatable<ShortcutOverrides>
{
    public static readonly ShortcutOverrides Empty = new();

    private readonly Dictionary<string, string?> _entries;

    public ShortcutOverrides()
    {
        _entries = new Dictionary<string, string?>(StringComparer.Ordinal);
    }

    public ShortcutOverrides(IEnumerable<KeyValuePair<string, string?>> entries)
    {
        _entries = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            if (!string.IsNullOrWhiteSpace(key))
                _entries[key] = value;
        }
    }

    public string? this[string key] => _entries[key];

    public IEnumerable<string> Keys => _entries.Keys;

    public IEnumerable<string?> Values => _entries.Values;

    public int Count => _entries.Count;

    public bool ContainsKey(string key) => _entries.ContainsKey(key);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out string? value) => _entries.TryGetValue(key, out value);

    public ShortcutOverrides With(string commandId, string? invariantGesture)
    {
        var copy = new Dictionary<string, string?>(_entries, StringComparer.Ordinal) { [commandId] = invariantGesture };
        return new ShortcutOverrides(copy);
    }

    public ShortcutOverrides Without(string commandId)
    {
        if (!_entries.ContainsKey(commandId))
            return this;
        var copy = new Dictionary<string, string?>(_entries, StringComparer.Ordinal);
        copy.Remove(commandId);
        return copy.Count == 0 ? Empty : new ShortcutOverrides(copy);
    }

    public IEnumerator<KeyValuePair<string, string?>> GetEnumerator() => _entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(ShortcutOverrides? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null || _entries.Count != other._entries.Count)
            return false;
        foreach (var (key, value) in _entries)
        {
            if (!other._entries.TryGetValue(key, out var otherValue) || !string.Equals(value, otherValue, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is ShortcutOverrides other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var key in _entries.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            hash.Add(key, StringComparer.Ordinal);
            hash.Add(_entries[key], StringComparer.Ordinal);
        }
        return hash.ToHashCode();
    }
}

public sealed class ShortcutOverridesJsonConverter : JsonConverter<ShortcutOverrides>
{
    public override ShortcutOverrides Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return ShortcutOverrides.Empty;

        var raw = JsonSerializer.Deserialize<Dictionary<string, string?>>(ref reader, options);
        return raw is null || raw.Count == 0 ? ShortcutOverrides.Empty : new ShortcutOverrides(raw);
    }

    public override void Write(Utf8JsonWriter writer, ShortcutOverrides value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize<IReadOnlyDictionary<string, string?>>(writer, value, options);
}

public static class KeyGestures
{
    private static readonly KeyGestureConverter Converter = new();

    public static bool AreEqual(KeyGesture? left, KeyGesture? right) =>
        left is null && right is null
        || (left is not null && right is not null && left.Key == right.Key && left.Modifiers == right.Modifiers);

    public static KeyGesture Create(Key key, ModifierKeys modifiers) =>
        key == Key.OemComma && modifiers == ModifierKeys.Control
            ? new KeyGesture(key, modifiers, Strings.Gesture_CtrlComma)
            : new KeyGesture(key, modifiers);

    public static string FormatInvariant(KeyGesture gesture)
    {
        var parts = new List<string>(4);
        if (gesture.Modifiers.HasFlag(ModifierKeys.Control))
            parts.Add("Ctrl");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Alt))
            parts.Add("Alt");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Shift))
            parts.Add("Shift");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Windows))
            parts.Add("Win");
        parts.Add(gesture.Key == Key.Enter ? "Enter" : gesture.Key.ToString());
        return string.Join('+', parts);
    }

    public static string FormatDisplay(KeyGesture? gesture) =>
        gesture?.GetDisplayStringForCulture(CultureInfo.CurrentUICulture) ?? string.Empty;

    public static bool TryParse(string? text, [MaybeNullWhen(false)] out KeyGesture gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length > 0 && Enum.TryParse<Key>(tokens[^1], ignoreCase: true, out var key))
        {
            var modifiers = ModifierKeys.None;
            var valid = true;
            for (var i = 0; i < tokens.Length - 1; i++)
            {
                switch (tokens[i].ToUpperInvariant())
                {
                    case "CTRL" or "CONTROL":
                        modifiers |= ModifierKeys.Control;
                        break;
                    case "ALT":
                        modifiers |= ModifierKeys.Alt;
                        break;
                    case "SHIFT":
                        modifiers |= ModifierKeys.Shift;
                        break;
                    case "WIN" or "WINDOWS":
                        modifiers |= ModifierKeys.Windows;
                        break;
                    default:
                        valid = false;
                        break;
                }
            }

            if (valid)
            {
                try
                {
                    gesture = Create(key, modifiers);
                    return true;
                }
                catch (NotSupportedException)
                {
                    return false;
                }
            }
        }

        try
        {
            if (Converter.ConvertFromInvariantString(text) is KeyGesture converted)
            {
                gesture = Create(converted.Key, converted.Modifiers);
                return true;
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or FormatException or ArgumentException)
        {
            // Fall through.
        }

        return false;
    }

    // Converts a WPF KeyDown / PreviewKeyDown event to a KeyGesture. Returns false for lone modifiers or invalid gestures.
    public static bool TryFromKeyEvent(KeyEventArgs e, [MaybeNullWhen(false)] out KeyGesture gesture)
    {
        gesture = null;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
            or Key.System or Key.DeadCharProcessed or Key.ImeProcessed)
            return false;

        try
        {
            gesture = Create(key, Keyboard.Modifiers);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }
}

public sealed record KeymapCommandInfo(string Id, string Text, string? LocalGestureText = null);

public static class Keymaps
{
    private static readonly IReadOnlyDictionary<string, KeyGesture> FireStudioPreset =
        new Dictionary<string, KeyGesture>(StringComparer.Ordinal)
        {
            ["file.connect"] = KeyGestures.Create(Key.O, ModifierKeys.Control | ModifierKeys.Shift),
            ["sql.new"] = KeyGestures.Create(Key.N, ModifierKeys.Control),
            ["query.newBuilder"] = KeyGestures.Create(Key.N, ModifierKeys.Control | ModifierKeys.Shift),
            ["file.open"] = KeyGestures.Create(Key.O, ModifierKeys.Control),
            ["file.save"] = KeyGestures.Create(Key.S, ModifierKeys.Control),
            ["file.saveAs"] = KeyGestures.Create(Key.S, ModifierKeys.Control | ModifierKeys.Shift),
            ["sql.run"] = KeyGestures.Create(Key.Enter, ModifierKeys.Control),
            ["sql.runScript"] = KeyGestures.Create(Key.F5, ModifierKeys.None),
            ["sql.runFromCaret"] = KeyGestures.Create(Key.F5, ModifierKeys.Shift),
            ["sql.continueScript"] = KeyGestures.Create(Key.F5, ModifierKeys.Control),
            ["sql.format"] = KeyGestures.Create(Key.F, ModifierKeys.Control | ModifierKeys.Shift),
            ["edit.findInTabs"] = KeyGestures.Create(Key.H, ModifierKeys.Control | ModifierKeys.Shift),
            ["database.properties"] = KeyGestures.Create(Key.Enter, ModifierKeys.Alt),
            ["view.explorer"] = KeyGestures.Create(Key.L, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.output"] = KeyGestures.Create(Key.O, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.dependencies"] = KeyGestures.Create(Key.D, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.history"] = KeyGestures.Create(Key.H, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.savedQueries"] = KeyGestures.Create(Key.Q, ModifierKeys.Control | ModifierKeys.Alt),
            ["debug.restart"] = KeyGestures.Create(Key.F5, ModifierKeys.Control | ModifierKeys.Shift),
            ["debug.toggleBreakpoint"] = KeyGestures.Create(Key.F9, ModifierKeys.None),
            ["debug.stepOver"] = KeyGestures.Create(Key.F10, ModifierKeys.None),
            ["debug.stepInto"] = KeyGestures.Create(Key.F11, ModifierKeys.None),
            ["debug.stepOut"] = KeyGestures.Create(Key.F11, ModifierKeys.Shift),
            ["debug.stepBack"] = KeyGestures.Create(Key.F11, ModifierKeys.Control | ModifierKeys.Shift),
            ["debug.runToCursor"] = KeyGestures.Create(Key.F10, ModifierKeys.Control),
            ["view.debug"] = KeyGestures.Create(Key.B, ModifierKeys.Control | ModifierKeys.Alt),
            ["tools.preferences"] = KeyGestures.Create(Key.OemComma, ModifierKeys.Control),
            ["shell.commandPalette"] = KeyGestures.Create(Key.K, ModifierKeys.Control),
            ["shell.quickOpen"] = KeyGestures.Create(Key.P, ModifierKeys.Control),
            ["shell.reopenClosedTab"] = KeyGestures.Create(Key.T, ModifierKeys.Control | ModifierKeys.Shift),
            ["shell.mruTabSwitcher"] = KeyGestures.Create(Key.Tab, ModifierKeys.Control),
        };

    private static readonly IReadOnlyDictionary<string, KeyGesture> IbExpertPreset =
        new Dictionary<string, KeyGesture>(StringComparer.Ordinal)
        {
            ["file.connect"] = KeyGestures.Create(Key.O, ModifierKeys.Control | ModifierKeys.Shift),
            ["sql.new"] = KeyGestures.Create(Key.N, ModifierKeys.Control),
            ["query.newBuilder"] = KeyGestures.Create(Key.N, ModifierKeys.Control | ModifierKeys.Shift),
            ["file.open"] = KeyGestures.Create(Key.O, ModifierKeys.Control),
            ["file.save"] = KeyGestures.Create(Key.S, ModifierKeys.Control),
            ["file.saveAs"] = KeyGestures.Create(Key.S, ModifierKeys.Control | ModifierKeys.Shift),
            ["sql.run"] = KeyGestures.Create(Key.F9, ModifierKeys.None),
            ["sql.runScript"] = KeyGestures.Create(Key.F9, ModifierKeys.Control),
            ["sql.runFromCaret"] = KeyGestures.Create(Key.F9, ModifierKeys.Shift),
            ["sql.continueScript"] = KeyGestures.Create(Key.F9, ModifierKeys.Control | ModifierKeys.Shift),
            ["sql.explainPlan"] = KeyGestures.Create(Key.E, ModifierKeys.Control),
            ["sql.format"] = KeyGestures.Create(Key.D, ModifierKeys.Control),
            ["edit.findInTabs"] = KeyGestures.Create(Key.H, ModifierKeys.Control | ModifierKeys.Shift),
            ["database.properties"] = KeyGestures.Create(Key.Enter, ModifierKeys.Alt),
            ["view.explorer"] = KeyGestures.Create(Key.L, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.output"] = KeyGestures.Create(Key.O, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.dependencies"] = KeyGestures.Create(Key.D, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.history"] = KeyGestures.Create(Key.H, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.savedQueries"] = KeyGestures.Create(Key.Q, ModifierKeys.Control | ModifierKeys.Alt),
            ["debug.restart"] = KeyGestures.Create(Key.F2, ModifierKeys.Control),
            ["debug.toggleBreakpoint"] = KeyGestures.Create(Key.F5, ModifierKeys.None),
            ["debug.stepOver"] = KeyGestures.Create(Key.F8, ModifierKeys.None),
            ["debug.stepInto"] = KeyGestures.Create(Key.F7, ModifierKeys.None),
            ["debug.stepOut"] = KeyGestures.Create(Key.F7, ModifierKeys.Shift),
            ["debug.stepBack"] = KeyGestures.Create(Key.F7, ModifierKeys.Control | ModifierKeys.Shift),
            ["debug.runToCursor"] = KeyGestures.Create(Key.F4, ModifierKeys.None),
            ["view.debug"] = KeyGestures.Create(Key.B, ModifierKeys.Control | ModifierKeys.Alt),
            ["tools.preferences"] = KeyGestures.Create(Key.OemComma, ModifierKeys.Control),
            ["shell.commandPalette"] = KeyGestures.Create(Key.K, ModifierKeys.Control),
            ["shell.quickOpen"] = KeyGestures.Create(Key.P, ModifierKeys.Control),
            ["shell.reopenClosedTab"] = KeyGestures.Create(Key.T, ModifierKeys.Control | ModifierKeys.Shift),
            ["shell.mruTabSwitcher"] = KeyGestures.Create(Key.Tab, ModifierKeys.Control),
        };

    private static readonly IReadOnlyDictionary<string, KeyGesture> VsCodePreset =
        new Dictionary<string, KeyGesture>(StringComparer.Ordinal)
        {
            ["file.connect"] = KeyGestures.Create(Key.O, ModifierKeys.Control | ModifierKeys.Shift),
            ["sql.new"] = KeyGestures.Create(Key.N, ModifierKeys.Control),
            ["query.newBuilder"] = KeyGestures.Create(Key.N, ModifierKeys.Control | ModifierKeys.Shift),
            ["file.open"] = KeyGestures.Create(Key.O, ModifierKeys.Control),
            ["file.save"] = KeyGestures.Create(Key.S, ModifierKeys.Control),
            ["file.saveAs"] = KeyGestures.Create(Key.S, ModifierKeys.Control | ModifierKeys.Shift),
            ["sql.run"] = KeyGestures.Create(Key.Enter, ModifierKeys.Control),
            ["sql.runScript"] = KeyGestures.Create(Key.F5, ModifierKeys.Control),
            ["sql.runFromCaret"] = KeyGestures.Create(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift),
            ["sql.continueScript"] = KeyGestures.Create(Key.F5, ModifierKeys.Control | ModifierKeys.Alt),
            ["sql.format"] = KeyGestures.Create(Key.F, ModifierKeys.Shift | ModifierKeys.Alt),
            ["edit.findInTabs"] = KeyGestures.Create(Key.H, ModifierKeys.Control | ModifierKeys.Shift),
            ["database.properties"] = KeyGestures.Create(Key.Enter, ModifierKeys.Alt),
            ["view.explorer"] = KeyGestures.Create(Key.E, ModifierKeys.Control | ModifierKeys.Shift),
            ["view.output"] = KeyGestures.Create(Key.U, ModifierKeys.Control | ModifierKeys.Shift),
            ["view.dependencies"] = KeyGestures.Create(Key.D, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.history"] = KeyGestures.Create(Key.H, ModifierKeys.Control | ModifierKeys.Alt),
            ["view.savedQueries"] = KeyGestures.Create(Key.Q, ModifierKeys.Control | ModifierKeys.Alt),
            ["debug.restart"] = KeyGestures.Create(Key.F5, ModifierKeys.Control | ModifierKeys.Shift),
            ["debug.toggleBreakpoint"] = KeyGestures.Create(Key.F9, ModifierKeys.None),
            ["debug.stepOver"] = KeyGestures.Create(Key.F10, ModifierKeys.None),
            ["debug.stepInto"] = KeyGestures.Create(Key.F11, ModifierKeys.None),
            ["debug.stepOut"] = KeyGestures.Create(Key.F11, ModifierKeys.Shift),
            ["debug.stepBack"] = KeyGestures.Create(Key.F11, ModifierKeys.Control | ModifierKeys.Shift),
            ["debug.runToCursor"] = KeyGestures.Create(Key.F10, ModifierKeys.Control),
            ["view.debug"] = KeyGestures.Create(Key.D, ModifierKeys.Control | ModifierKeys.Shift),
            ["tools.preferences"] = KeyGestures.Create(Key.OemComma, ModifierKeys.Control),
            ["shell.commandPalette"] = KeyGestures.Create(Key.K, ModifierKeys.Control),
            ["shell.quickOpen"] = KeyGestures.Create(Key.P, ModifierKeys.Control),
            ["shell.reopenClosedTab"] = KeyGestures.Create(Key.T, ModifierKeys.Control | ModifierKeys.Shift),
            ["shell.mruTabSwitcher"] = KeyGestures.Create(Key.Tab, ModifierKeys.Control),
        };

    public static IReadOnlyDictionary<string, KeyGesture> GetPreset(KeymapPreset preset) => preset switch
    {
        KeymapPreset.IbExpert => IbExpertPreset,
        KeymapPreset.VsCode => VsCodePreset,
        _ => FireStudioPreset,
    };

    public static KeyGesture? GetPresetGesture(KeymapPreset preset, string commandId) =>
        GetPreset(preset).TryGetValue(commandId, out var gesture) ? gesture : null;

    // Effective gesture for a command given preset + per-command overrides.
    public static KeyGesture? ResolveGesture(AppSettings settings, string commandId)
    {
        if (settings.KeymapOverrides.TryGetValue(commandId, out var raw))
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            if (KeyGestures.TryParse(raw, out var parsed))
                return parsed;
        }
        return GetPresetGesture(settings.KeymapPreset, commandId);
    }

    public static void Apply(CommandRegistry registry, AppSettings settings)
    {
        var resolved = new Dictionary<string, KeyGesture?>(StringComparer.Ordinal);
        foreach (var command in registry.All)
            resolved[command.Id] = ResolveGesture(settings, command.Id);
        registry.ApplyGestures(resolved);
    }

    // Keeps view-local KeyBindings (e.g. SqlEditorView / QueryBuilderView) aligned with CommandRegistry
    // so preset swaps and custom shortcuts take effect inside focused documents too.
    public static void SyncInputBindings(
        System.Windows.UIElement target,
        CommandRegistry registry,
        IReadOnlyList<(string CommandId, ICommand LocalCommand)> mappings)
    {
        var localCommands = mappings.Select(m => m.LocalCommand).ToHashSet();
        for (var i = target.InputBindings.Count - 1; i >= 0; i--)
        {
            if (target.InputBindings[i] is KeyBinding binding && localCommands.Contains(binding.Command))
                target.InputBindings.RemoveAt(i);
        }

        foreach (var (commandId, localCommand) in mappings)
        {
            if (registry.TryGet(commandId, out var appCommand) && appCommand.Gesture is { } gesture)
                target.InputBindings.Add(new KeyBinding(localCommand, gesture));
        }
    }

    public static string StripAccessKey(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('_', StringComparison.Ordinal))
            return text;

        var buffer = new char[text.Length];
        var length = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '_')
            {
                if (i + 1 < text.Length && text[i + 1] == '_')
                    buffer[length++] = text[++i];
                continue;
            }
            buffer[length++] = text[i];
        }
        return new string(buffer, 0, length);
    }

    // Fallback list for Preferences when opened without a live CommandRegistry (e.g. unit tests).
    public static IReadOnlyList<KeymapCommandInfo> DefaultCommands() =>
    [
        new("file.connect", Strings.Command_FileConnect),
        new("sql.new", Strings.Command_NewSqlEditor),
        new("query.newBuilder", Strings.Command_NewQueryBuilder),
        new("file.open", Strings.Command_OpenSqlFile),
        new("file.save", Strings.Command_Save),
        new("file.saveAs", Strings.Command_SaveAs),
        new("sql.run", Strings.Command_Run),
        new("sql.runScriptFile", Strings.Script_RunFile),
        new("sql.runScript", Strings.Command_RunScript),
        new("sql.runFromCaret", Strings.Command_RunFromCaret),
        new("sql.continueScript", Strings.Command_ContinueScript),
        new("sql.explainPlan", Strings.SqlPlan_Explain),
        new("sql.profile", Strings.Command_SqlProfile),
        new("sql.format", Strings.Command_Format),
        new("sql.compareTabs", Strings.Command_CompareSqlTabs),
        new("edit.findInTabs", Strings.Command_FindInTabs),
        new("sql.saveToLibrary", Strings.Command_SqlSaveToLibrary),
        new("database.disconnect", Strings.Command_Disconnect),
        new("database.properties", Strings.Command_DatabaseProperties),
        new("database.compare", Strings.Command_CompareSchemas),
        new("table.compare", Strings.Command_CompareTableData),
        new("database.documentation", Strings.Command_GenerateDatabaseDocumentation),
        new("database.designer", Strings.Command_DatabaseDesigner),
        new("database.security", Strings.Command_DatabaseSecurity),
        new("database.maintenance", Strings.Command_DatabaseMaintenance),
        new("database.activeTransactions", Strings.Command_ActiveTransactions),
        new("database.sqlMonitor", Strings.Command_SqlMonitor),
        new("database.trace", Strings.Command_TraceViewer),
        new("database.codeAnalyzer", Strings.Command_CodeAnalyzer),
        new("database.indexStatistics", Strings.Command_IndexStatistics),
        new("database.statistics", Strings.Command_DatabaseStatistics),
        new("firebird.instances", Strings.Command_FirebirdInstances),
        new("file.exit", Strings.Command_FileExit),
        new("view.explorer", Strings.Command_ViewExplorer),
        new("view.revealObject", Strings.Command_RevealObject),
        new("view.output", Strings.Command_ViewOutput),
        new("view.dependencies", Strings.Command_ViewDependencies),
        new("view.history", Strings.Command_ViewHistory),
        new("view.savedQueries", Strings.Command_ViewSavedQueries),
        new("debug.start", Strings.Command_DebugStart, Strings.Gesture_F5),
        new("debug.continue", Strings.Command_DebugContinue),
        new("debug.pause", Strings.Command_DebugPause),
        new("debug.stop", Strings.Command_DebugStop, Strings.Gesture_ShiftF5),
        new("debug.restart", Strings.Command_DebugRestart),
            new("debug.toggleBreakpoint", Strings.Command_DebugToggleBreakpoint),
        new("debug.stepOver", Strings.Command_DebugStepOver),
        new("debug.stepInto", Strings.Command_DebugStepInto),
        new("debug.stepOut", Strings.Command_DebugStepOut),
        new("debug.stepBack", Strings.Command_DebugStepBack),
        new("debug.runToCursor", Strings.Command_DebugRunToCursor),
        new("view.debug", Strings.Command_ViewDebug),
        new("tools.preferences", Strings.Command_Preferences),
        new("tools.setupWizard", Strings.Command_SetupWizard),
        new("tools.dataPump", Strings.Command_DataPump),
        new("connections.export", Strings.Command_ExportConnections),
        new("connections.import", Strings.Command_ImportConnections),
        new("view.welcome", Strings.Command_ViewWelcome),
        new("view.focusMode", Strings.Command_ViewFocusMode, Strings.Gesture_F11),
        new("shell.commandPalette", Strings.Command_CommandPalette),
        new("shell.quickOpen", Strings.Command_QuickOpen),
        new("shell.reopenClosedTab", Strings.Command_ReopenClosedTab),
        new("shell.mruTabSwitcher", Strings.Command_MruTabSwitcher),
    ];
}
