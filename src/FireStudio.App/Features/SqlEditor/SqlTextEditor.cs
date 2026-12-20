using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;
using FireStudio.Bridge;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;

namespace FireStudio.App.Features.SqlEditor;

// AvalonEdit with Firebird SQL highlighting and the editor chrome of docs/theme.md, section 11:
// line numbers, the caret's line, the matching bracket and indent guides. Every colour is a
// dependency property that the theme's style (Theming/Controls/SqlEditor.xaml) sets with
// DynamicResource, so switching themes repaints the text at once. Ctrl+/ comments lines in and
// out; Ctrl+F and F3 search; Ctrl+Space lists the names and keywords that fit at the caret (see
// SqlCompletion), as does typing "." or a name when SuggestAsYouType is on.
public sealed class SqlTextEditor : TextEditor
{
    private List<SqlToken>? _tokens;
    private (int Open, int Close)? _brackets;
    private TextSegmentCollection<ProblemSegment>? _problems;
    private TextSegmentCollection<ProblemSegment>? _scriptProblems;
    private ScriptGutterMargin? _gutterMargin;
    private BookmarkMargin? _bookmarkMargin;
    private TextAnchor? _pauseStart;
    private TextAnchor? _pauseEnd;
    private TextAnchor? _continueAnchor;
    private readonly ToolTip _problemTip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
    private (int Start, int Length)? _hoveredSymbol;
    private int? _contextMenuOffset;
    private readonly Separator _navigationSeparator = new();
    private readonly MenuItem _goToDefinitionMenuItem = new();
    private readonly MenuItem _findUsagesMenuItem = new();
    private FoldingManager? _foldingManager;
    private DispatcherTimer? _foldingTimer;
    internal SqlMultiCursor MultiCursor { get; }
    public bool HasMultipleCursors => MultiCursor.IsActive;

    public SqlTextEditor()
    {
        MultiCursor = new SqlMultiCursor(this);
        ShowLineNumbers = true;
        WordWrap = false;
        Options.ConvertTabsToSpaces = true;
        Options.IndentationSize = 4;
        Options.HighlightCurrentLine = true;
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        Options.EnableRectangularSelection = true;

        // Line numbers with room around them, without AvalonEdit's dotted separator.
        ReplaceLineNumberSeparator();

        var view = TextArea.TextView;
        view.SetResourceReference(TextView.NonPrintableCharacterBrushProperty, "Brush.Text.Muted");
        view.LineTransformers.Add(new Colorizer(this));
        view.BackgroundRenderers.Add(new IndentGuides(this));
        view.BackgroundRenderers.Add(new Markers(this));
        view.BackgroundRenderers.Add(new DebugStatementRenderer(this));

        SearchPanel = SearchPanel.Install(this);
        // Install sets its own marker colour (overriding styles), and setting MarkerCornerRadius via
        // style runs before AttachInternal creates its renderer, so both are set here after Install.
        SearchPanel.SetResourceReference(SearchPanel.MarkerBrushProperty, "Brush.Editor.SearchMatch");
        SearchPanel.MarkerCornerRadius = 2;

        TextArea.Caret.PositionChanged += (_, _) =>
        {
            FindBrackets();
            RefreshParameterInfoIfOpen();
        };
        DocumentChanged += (_, _) => WatchDocument();
        Unloaded += (_, _) => CloseParameterInfo();
        WatchDocument();

        var toggleComment = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(toggleComment, (_, _) => ToggleComment()));
        InputBindings.Add(new KeyBinding(toggleComment, Key.OemQuestion, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(toggleComment, Key.Divide, ModifierKeys.Control));

        // F8 / Shift+F8: the next or previous problem the syntax check found.
        var nextProblem = new RoutedCommand();
        var previousProblem = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(nextProblem, (_, _) => GoToProblem(forward: true)));
        CommandBindings.Add(new CommandBinding(previousProblem, (_, _) => GoToProblem(forward: false)));
        InputBindings.Add(new KeyBinding(nextProblem, Key.F8, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(previousProblem, Key.F8, ModifierKeys.Shift));

        // Ctrl+Space: what fits at the caret. Ctrl+Shift+Space: routine parameter info.
        var complete = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(complete, (_, _) => _ = ShowCompletionAsync(explicitly: true)));
        InputBindings.Add(new KeyBinding(complete, Key.Space, ModifierKeys.Control));

        var parameterInfo = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(parameterInfo, (_, _) => _ = ShowParameterInfoAsync(explicitly: true)));
        InputBindings.Add(new KeyBinding(parameterInfo, Key.Space, ModifierKeys.Control | ModifierKeys.Shift));
        TextArea.TextEntering += OnTextEntering;
        TextArea.TextEntered += OnTextEntered;
        TextArea.PreviewKeyDown += OnTextAreaPreviewKeyDown;
        AllowDrop = true;
        PreviewDragOver += OnEditorPreviewDragOver;
        PreviewDrop += OnEditorPreviewDrop;

        // Hovering over a problem shows Firebird's message.
        _problemTip.SetResourceReference(StyleProperty, typeof(ToolTip));
        MouseHover += OnMouseHover;
        MouseHoverStopped += (_, _) => _problemTip.IsOpen = false;
        TextArea.SelectionForeground = null;

        MultiCursor.Attach();
        MultiCursor.Changed += (_, _) =>
        {
            if (HasMultipleCursors)
            {
                _completionRequest++;
                _completion?.Close();
                OfferedCompletions = null;
                CloseParameterInfo();
            }
        };
        InitializeSymbolNavigation();
    }

    // ---- Symbol navigation (F12 / Ctrl+Click / Shift+F12) ----

    public Func<SchemaOutline?>? CurrentOutline { get; set; }

    public event EventHandler<SqlSymbolTarget>? GoToDefinitionRequested;

    public event EventHandler<SqlSymbolTarget>? FindUsagesRequested;

    private void InitializeSymbolNavigation()
    {
        PreviewKeyDown += OnNavigationPreviewKeyDown;
        PreviewKeyUp += OnNavigationPreviewKeyUp;
        MouseLeave += (_, _) => ClearHoveredSymbol();

        var view = TextArea.TextView;
        view.MouseMove += OnTextViewMouseMove;
        view.PreviewMouseLeftButtonDown += OnTextViewPreviewMouseLeftButtonDown;
        view.PreviewMouseRightButtonDown += OnTextViewPreviewMouseRightButtonDown;

        _goToDefinitionMenuItem.Header = Strings.SqlEditor_GoToDefinition;
        _goToDefinitionMenuItem.InputGestureText = "F12";
        _goToDefinitionMenuItem.Click += (_, _) =>
        {
            var offset = _contextMenuOffset;
            _contextMenuOffset = null;
            _ = TriggerGoToDefinitionAsync(offset);
        };

        _findUsagesMenuItem.Header = Strings.SqlEditor_FindUsages;
        _findUsagesMenuItem.InputGestureText = "Shift+F12";
        _findUsagesMenuItem.Click += (_, _) =>
        {
            var offset = _contextMenuOffset;
            _contextMenuOffset = null;
            _ = TriggerFindUsagesAsync(offset);
        };

        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Command = ApplicationCommands.Cut });
        menu.Items.Add(new MenuItem { Command = ApplicationCommands.Copy });
        menu.Items.Add(new MenuItem { Command = ApplicationCommands.Paste });
        var lineTools = new MenuItem { Header = Strings.SqlEditor_LineTools };
        AddLineTool(lineTools, Strings.SqlEditor_DuplicateLines, "Shift+Alt+Down", SqlLineCommand.Duplicate);
        AddLineTool(lineTools, Strings.SqlEditor_MoveLinesUp, "Alt+Up", SqlLineCommand.MoveUp);
        AddLineTool(lineTools, Strings.SqlEditor_MoveLinesDown, "Alt+Down", SqlLineCommand.MoveDown);
        AddLineTool(lineTools, Strings.SqlEditor_JoinLines, "Ctrl+J", SqlLineCommand.Join);
        AddLineTool(lineTools, Strings.SqlEditor_SortLines, "", SqlLineCommand.Sort);
        AddLineTool(lineTools, Strings.SqlEditor_UpperCase, "", SqlLineCommand.UpperCase);
        AddLineTool(lineTools, Strings.SqlEditor_LowerCase, "", SqlLineCommand.LowerCase);
        menu.Opened += (_, _) => lineTools.IsEnabled = !IsReadOnly;
        menu.Items.Add(lineTools);
        menu.Items.Add(new Separator());
        AddEditorMenuItem(menu, Strings.SqlEditor_GoToLine, "Ctrl+G", OpenGoToLine, () => Document is not null);
        AddEditorMenuItem(menu, Strings.SqlEditor_ToggleBookmark, "Ctrl+F2", ToggleBookmark, () => Document is not null);
        AddEditorMenuItem(menu, Strings.SqlEditor_NextBookmark, "F2", () => GoToBookmark(true), () => BookmarkLines.Count > 0);
        AddEditorMenuItem(menu, Strings.SqlEditor_PreviousBookmark, "Shift+F2", () => GoToBookmark(false), () => BookmarkLines.Count > 0);
        AddEditorMenuItem(menu, Strings.SqlEditor_ClearBookmarks, "", () => BookmarkLines = [], () => BookmarkLines.Count > 0);
        menu.Items.Add(new Separator());
        AddCursorMenuItem(menu, Strings.SqlEditor_SelectNextOccurrence, "Ctrl+Shift+M", () => MultiCursor.SelectOccurrences(false));
        AddCursorMenuItem(menu, Strings.SqlEditor_SelectAllOccurrences, "Ctrl+Shift+L", () => MultiCursor.SelectOccurrences(true));
        AddCursorMenuItem(menu, Strings.SqlEditor_AddCursorAbove, "Ctrl+Alt+Up", () => MultiCursor.AddCursorOnLine(-1));
        AddCursorMenuItem(menu, Strings.SqlEditor_AddCursorBelow, "Ctrl+Alt+Down", () => MultiCursor.AddCursorOnLine(1));
        menu.Items.Add(_navigationSeparator);
        menu.Items.Add(_goToDefinitionMenuItem);
        menu.Items.Add(_findUsagesMenuItem);
        menu.Opened += OnEditorContextMenuOpened;
        ContextMenu = menu;
    }

    private void AddCursorMenuItem(ContextMenu menu, string title, string gesture, Action action)
        => AddEditorMenuItem(menu, title, gesture, action, () => !IsReadOnly);

    private static void AddEditorMenuItem(ContextMenu menu, string title, string gesture, Action action, Func<bool> enabled)
    {
        var item = new MenuItem { Header = title, InputGestureText = gesture };
        item.Click += (_, _) => action();
        menu.Opened += (_, _) => item.IsEnabled = enabled();
        menu.Items.Add(item);
    }

    private void AddLineTool(MenuItem menu, string title, string gesture, SqlLineCommand command)
    {
        var item = new MenuItem { Header = title, InputGestureText = gesture };
        item.Click += (_, _) => ApplyLineTool(command);
        menu.Items.Add(item);
    }

    internal void ApplyLineTool(SqlLineCommand command)
    {
        if (Document is not { } document || IsReadOnly)
            return;
        MultiCursor.Clear();
        var selectionStart = SelectionStart;
        var anchor = CaretOffset == selectionStart ? selectionStart + SelectionLength : selectionStart;
        var result = SqlLineTools.Apply(document, anchor, CaretOffset, BookmarkLines, command);
        BookmarkLines = result.Bookmarks;
        using (TextArea.AllowCaretOutsideSelection())
        {
            TextArea.Selection = Selection.Create(TextArea, result.Anchor, result.Caret);
            CaretOffset = result.Caret;
        }
        TextArea.Caret.BringCaretToView();
    }

    public async Task<bool> TriggerGoToDefinitionAsync(int? offset = null)
    {
        if (GoToDefinitionRequested is null)
            return false;

        var target = await ResolveSymbolAtAsync(offset ?? CaretOffset);
        if (target is null)
            return false;

        GoToDefinitionRequested.Invoke(this, target);
        return true;
    }

    public async Task<bool> TriggerFindUsagesAsync(int? offset = null)
    {
        if (FindUsagesRequested is null)
            return false;

        var target = await ResolveSymbolAtAsync(offset ?? CaretOffset);
        if (target is null)
            return false;

        FindUsagesRequested.Invoke(this, target);
        return true;
    }

    private async Task<SqlSymbolTarget?> ResolveSymbolAtAsync(int offset)
    {
        if (Document is not { } document)
            return null;

        var outline = CurrentOutline?.Invoke();
        if (outline is null && OutlineSource is { } source)
        {
            try
            {
                outline = await source();
            }
            catch (CoreException)
            {
                return null;
            }
        }

        if (outline is null || !ReferenceEquals(Document, document))
            return null;

        return SqlSymbolResolver.Resolve(document.Text, offset, outline, Tokens);
    }

    private void OnNavigationPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var lineCommand = (key, Keyboard.Modifiers) switch
        {
            (Key.Down, ModifierKeys.Shift | ModifierKeys.Alt) => SqlLineCommand.Duplicate,
            (Key.Up, ModifierKeys.Alt) => SqlLineCommand.MoveUp,
            (Key.Down, ModifierKeys.Alt) => SqlLineCommand.MoveDown,
            (Key.J, ModifierKeys.Control) => SqlLineCommand.Join,
            _ => (SqlLineCommand?)null,
        };
        if (lineCommand is { } command && !IsReadOnly)
        {
            ApplyLineTool(command);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenGoToLine();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.Control && Presentation is null)
        {
            ToggleBookmark();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F2 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            GoToBookmark(Keyboard.Modifiers == ModifierKeys.None);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F12 && Keyboard.Modifiers == ModifierKeys.None && GoToDefinitionRequested is not null)
        {
            _ = TriggerGoToDefinitionAsync();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F12 && Keyboard.Modifiers == ModifierKeys.Shift && FindUsagesRequested is not null)
        {
            _ = TriggerFindUsagesAsync();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
            UpdateHoveredSymbol(Mouse.GetPosition(this));
    }

    private void OnNavigationPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
            ClearHoveredSymbol();
    }

    private void OnTextViewMouseMove(object sender, MouseEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
            UpdateHoveredSymbol(e.GetPosition(this));
        else
            ClearHoveredSymbol();
    }

    private void OnTextViewPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (GoToDefinitionRequested is null || Keyboard.Modifiers != ModifierKeys.Control)
            return;

        if (OffsetFromPoint(e.GetPosition(this)) is not { } offset)
            return;

        ClearHoveredSymbol();
        e.Handled = true;
        _ = TriggerGoToDefinitionAsync(offset);
    }

    private void OnTextViewPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e) =>
        _contextMenuOffset = OffsetFromPoint(e.GetPosition(this));

    private void OnEditorContextMenuOpened(object sender, RoutedEventArgs e)
    {
        var hasHandlers = GoToDefinitionRequested is not null || FindUsagesRequested is not null;
        var visibility = hasHandlers ? Visibility.Visible : Visibility.Collapsed;
        _navigationSeparator.Visibility = visibility;
        _goToDefinitionMenuItem.Visibility = GoToDefinitionRequested is not null ? Visibility.Visible : Visibility.Collapsed;
        _findUsagesMenuItem.Visibility = FindUsagesRequested is not null ? Visibility.Visible : Visibility.Collapsed;

        if (!hasHandlers || Document is not { } document)
            return;

        var offset = _contextMenuOffset ?? CaretOffset;
        var canResolve = CurrentOutline?.Invoke() is { } outline
            ? SqlSymbolResolver.Resolve(document.Text, offset, outline, Tokens) is not null
            : OutlineSource is not null;

        _goToDefinitionMenuItem.IsEnabled = GoToDefinitionRequested is not null && canResolve;
        _findUsagesMenuItem.IsEnabled = FindUsagesRequested is not null && canResolve;
    }

    private int? OffsetFromPoint(Point point)
    {
        if (Document is null)
            return null;

        var position = GetPositionFromPoint(point);
        if (position is not { } textPos)
            return null;

        return Document.GetOffset(textPos.Line, textPos.Column);
    }

    private void UpdateHoveredSymbol(Point point)
    {
        if (GoToDefinitionRequested is null || Document is not { } document || CurrentOutline?.Invoke() is not { } outline)
        {
            ClearHoveredSymbol();
            return;
        }

        var next = OffsetFromPoint(point) is { } offset &&
                   SqlSymbolResolver.Resolve(document.Text, offset, outline, Tokens) is { } target
            ? (target.TokenStart, target.TokenLength)
            : ((int Start, int Length)?)null;

        if (_hoveredSymbol == next)
            return;

        _hoveredSymbol = next;
        TextArea.TextView.Cursor = next is not null ? Cursors.Hand : null;
        TextArea.TextView.Redraw();
    }

    private void ClearHoveredSymbol()
    {
        if (_hoveredSymbol is null)
            return;

        _hoveredSymbol = null;
        TextArea.TextView.Cursor = null;
        TextArea.TextView.Redraw();
    }

    // ---- Completion & Parameter Info ----

    private CompletionWindow? _completion;
    private int _completionRequest;
    private InsightWindow? _parameterInfo;
    private int _parameterInfoRequest;

    // Where the names completion offers come from: the schema outline of the tab's database, or
    // null (keywords only) when there is none.
    public Func<Task<SchemaOutline?>>? OutlineSource { get; set; }

    // For DML trigger bodies: the owning table or view whose columns NEW. and OLD. resolve to.
    public Func<string?>? TriggerRelation { get; set; }

    public static readonly DependencyProperty SuggestAsYouTypeProperty = DependencyProperty.Register(
        nameof(SuggestAsYouType), typeof(bool), typeof(SqlTextEditor), new PropertyMetadata(true));

    // Whether typing "." or the second letter of a name opens the list (Ctrl+Space always does).
    public bool SuggestAsYouType
    {
        get => (bool)GetValue(SuggestAsYouTypeProperty);
        set => SetValue(SuggestAsYouTypeProperty, value);
    }

    // What the last completion offered for the word at the caret, best first; null when it
    // offered nothing. Set even where no list can be shown (an editor outside a window).
    public IReadOnlyList<SqlCompletionItem>? OfferedCompletions { get; private set; }

    public bool IsCompletionOpen => _completion is not null;

    public SqlParameterInfoResult? ActiveParameterInfo { get; private set; }

    public bool IsParameterInfoOpen => _parameterInfo is not null;

    public async Task ShowParameterInfoAsync(bool explicitly)
    {
        if (HasMultipleCursors || (!explicitly && IsReadOnly) || Document is null)
            return;

        var request = ++_parameterInfoRequest;
        var outline = CurrentOutline?.Invoke();
        if (outline is null && OutlineSource is { } source)
        {
            try
            {
                outline = await source();
            }
            catch (CoreException)
            {
                return;
            }
        }

        if (request != _parameterInfoRequest || Document is not { } document)
            return;

        ApplyParameterInfo(SqlParameterInfo.Resolve(document.Text, CaretOffset, outline, Tokens));
    }

    private void RefreshParameterInfoIfOpen()
    {
        if (_parameterInfo is null && ActiveParameterInfo is null)
            return;
        if (Document is not { } document || CurrentOutline?.Invoke() is not { } outline)
        {
            CloseParameterInfo();
            return;
        }

        ApplyParameterInfo(SqlParameterInfo.Resolve(document.Text, CaretOffset, outline, Tokens));
    }

    private void ApplyParameterInfo(SqlParameterInfoResult? result)
    {
        if (result is null)
        {
            CloseParameterInfo();
            return;
        }

        ActiveParameterInfo = result;
        if (PresentationSource.FromVisual(TextArea) is null)
            return;

        var model = SqlParameterInfoModel.From(result);
        if (_parameterInfo is not null && _parameterInfo.StartOffset == result.OpenParenOffset)
        {
            _parameterInfo.Content = model;
            return;
        }

        var previous = _parameterInfo;
        _parameterInfo = null;
        previous?.Close();

        var window = new InsightWindow(TextArea)
        {
            StartOffset = result.OpenParenOffset,
            AllowsTransparency = true,
            Content = model,
        };
        window.SetResourceReference(StyleProperty, "Window.ParameterInfo");
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_parameterInfo, window))
            {
                _parameterInfo = null;
                ActiveParameterInfo = null;
            }
        };
        _parameterInfo = window;
        window.Show();
    }

    internal void CloseParameterInfo()
    {
        _parameterInfoRequest++;
        ActiveParameterInfo = null;
        var window = _parameterInfo;
        _parameterInfo = null;
        window?.Close();
    }

    // Lists what fits at the caret. Opened by typing (not explicitly), it stays closed when
    // nothing matches or the word is already complete; asked for (Ctrl+Space), a single match is
    // put in at once.
    public async Task ShowCompletionAsync(bool explicitly)
    {
        if (HasMultipleCursors)
            return;
        var request = ++_completionRequest;
        SchemaOutline? outline = null;
        if (OutlineSource is { } source)
            outline = await source();
        if (request != _completionRequest || Document is not { } document)
            return;

        _completion?.Close();
        OfferedCompletions = null;
        var result = SqlCompletion.Complete(document.Text, CaretOffset, outline, TriggerRelation?.Invoke());
        if (result is null)
            return;
        var matching = SqlCompletion.Matching(result.Items, result.Prefix);
        var typed = result.Prefix.TrimStart('"');
        if (matching.Count == 0 || !explicitly && matching.Count == 1 && string.Equals(matching[0].Text, typed, StringComparison.OrdinalIgnoreCase))
            return;
        OfferedCompletions = matching;

        if (explicitly && matching.Count == 1 && typed.Length > 0)
        {
            document.Replace(result.Start, result.End - result.Start, matching[0].InsertText);
            return;
        }

        // The list is a window placed under the caret, which needs the editor on screen.
        if (PresentationSource.FromVisual(TextArea) is null)
            return;

        var window = new CompletionWindow(TextArea)
        {
            StartOffset = result.Start,
            EndOffset = result.End,
            CloseWhenCaretAtBeginning = false,
            AllowsTransparency = true,
            Width = 420,
        };
        window.SetResourceReference(StyleProperty, "Window.Completion");
        var entries = window.CompletionList.CompletionData;
        for (var i = 0; i < result.Items.Count; i++)
            entries.Add(new SqlCompletionEntry(result.Items[i], result.Items.Count - i));
        window.Closed += (_, _) =>
        {
            if (_completion == window)
                _completion = null;
        };
        _completion = window;
        window.Show();
        window.CompletionList.SelectItem(result.Prefix);
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    // A character that cannot be part of a name ends the word: the list closes without putting
    // anything in (Enter and Tab put the selected item in).
    private void OnTextEntering(object sender, TextCompositionEventArgs e)
    {
        if (MultiCursor.Insert(e.Text))
        {
            e.Handled = true;
            return;
        }
        if (_completion is not null && e.Text.Length > 0 && !IsNamePart(e.Text[0]))
            _completion.Close();
        if (AutoCloseBrackets && !IsReadOnly && !HasMultipleCursors && e.Text.Length == 1 && Document is not null
            && SqlAutoClose.TryHandleChar(Document, SelectionStart, SelectionLength, e.Text[0], out var nextOffset))
        {
            CaretOffset = nextOffset;
            e.Handled = true;
            if (e.Text[0] == '(' && SuggestAsYouType)
                _ = ShowParameterInfoAsync(explicitly: false);
        }
    }

    private void OnTextAreaPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape
            && Keyboard.Modifiers == ModifierKeys.None
            && (_parameterInfo is not null || ActiveParameterInfo is not null))
        {
            CloseParameterInfo();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Back
            && Keyboard.Modifiers == ModifierKeys.None
            && AutoCloseBrackets
            && !IsReadOnly
            && !HasMultipleCursors
            && Document is not null
            && SqlAutoClose.TryHandleBackspace(Document, CaretOffset, SelectionLength))
        {
            e.Handled = true;
        }
    }

    private void OnEditorPreviewDragOver(object sender, DragEventArgs e)
    {
        if (!IsReadOnly && DatabaseObjectDrag.ExtractIdentifier(e.Data) is not null)
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnEditorPreviewDrop(object sender, DragEventArgs e)
    {
        if (IsReadOnly || Document is null || DatabaseObjectDrag.ExtractIdentifier(e.Data) is not { } identifier)
            return;

        var pos = GetPositionFromPoint(e.GetPosition(this));
        var offset = pos is { } textPos ? Document.GetOffset(textPos.Location) : CaretOffset;
        InsertDroppedIdentifier(identifier, offset);
        TextArea.Focus();
        e.Handled = true;
    }

    internal void InsertDroppedIdentifier(string identifier, int offset)
    {
        if (Document is null || string.IsNullOrEmpty(identifier))
            return;

        var clamped = Math.Clamp(offset, 0, Document.TextLength);
        Document.Insert(clamped, identifier);
        CaretOffset = clamped + identifier.Length;
    }

    private void OnTextEntered(object sender, TextCompositionEventArgs e)
    {
        if (LiveKeywordCasing && LiveKeywordCase != KeywordCase.AsTyped && !IsReadOnly && !HasMultipleCursors
            && Document is not null && SqlLiveKeywordCasing.IsDelimiter(e.Text))
        {
            var wordEnd = CaretOffset - e.Text.Length;
            SqlLiveKeywordCasing.TryCaseWordBeforeOffset(Document, wordEnd, LiveKeywordCase);
        }

        if (!HasMultipleCursors && !IsReadOnly && Document is not null && e.Text.Length == 1)
        {
            var entered = e.Text[0];
            if (entered is '(' or ',' && SuggestAsYouType)
                _ = ShowParameterInfoAsync(explicitly: false);
            else if (entered == ')' && (_parameterInfo is not null || ActiveParameterInfo is not null))
                RefreshParameterInfoIfOpen();
        }

        if (HasMultipleCursors || !SuggestAsYouType || _completion is not null || e.Text.Length != 1 || Document is null)
            return;
        var c = e.Text[0];
        if (c == '.' || IsNamePart(c) && NameLengthBeforeCaret() == 2)
            _ = ShowCompletionAsync(explicitly: false);
    }

    // Length of the name that ends at the caret; 0 when what is there starts with a digit.
    private int NameLengthBeforeCaret()
    {
        var start = CaretOffset;
        while (start > 0 && IsNamePart(Document.GetCharAt(start - 1)))
            start--;
        return start < CaretOffset && char.IsAsciiDigit(Document.GetCharAt(start)) ? 0 : CaretOffset - start;
    }

    // ---- Problems found by the syntax check ----

    // A problem's token, kept in step with edits; hidden once its statement is edited (until the
    // next check says again what is wrong with it).
    private sealed class ProblemSegment(SqlCheckProblem problem, TextAnchor statementStart, TextAnchor statementEnd) : TextSegment
    {
        public SqlCheckProblem Problem { get; } = problem;

        public TextAnchor StatementStart { get; } = statementStart;

        public TextAnchor StatementEnd { get; } = statementEnd;

        public bool IsHidden { get; set; }
    }

    // Shows what the syntax check found in the current text (offsets as of now), replacing what it
    // showed before.
    public void ShowProblems(IReadOnlyList<SqlCheckProblem> problems)
    {
        _problemTip.IsOpen = false;
        if (Document is not { } document)
            return;
        _problems = BuildSegments(document, problems);
        TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    // Shows runtime script failures in the editor, kept apart from syntax-check passes so re-checks
    // do not erase them. F8 / Shift+F8 navigates both.
    public void ShowScriptProblems(IReadOnlyList<SqlCheckProblem> problems)
    {
        _problemTip.IsOpen = false;
        if (Document is not { } document)
            return;
        _scriptProblems = BuildSegments(document, problems);
        TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    private static TextSegmentCollection<ProblemSegment> BuildSegments(TextDocument document, IReadOnlyList<SqlCheckProblem> problems)
    {
        var collection = new TextSegmentCollection<ProblemSegment>(document);
        foreach (var problem in problems)
        {
            if (problem.Start < 0 || problem.Start + problem.Length > document.TextLength)
                continue;
            var start = document.CreateAnchor(Math.Clamp(problem.StatementStart, 0, document.TextLength));
            var end = document.CreateAnchor(Math.Clamp(problem.StatementEnd, 0, document.TextLength));
            end.MovementType = AnchorMovementType.AfterInsertion;
            collection.Add(new ProblemSegment(problem, start, end) { StartOffset = problem.Start, Length = problem.Length });
        }
        return collection;
    }

    // The problems shown now (syntax check + runtime script failures), in text order.
    public IReadOnlyList<(int Offset, int Length, string Message)> VisibleProblems
    {
        get
        {
            List<ProblemSegment> all = [];
            if (_problems is not null)
                all.AddRange(_problems.Where(s => !s.IsHidden));
            if (_scriptProblems is not null)
                all.AddRange(_scriptProblems.Where(s => !s.IsHidden));

            if (all.Count == 0)
                return [];

            return all.OrderBy(s => s.StartOffset)
                .DistinctBy(s => s.StartOffset)
                .Select(s => (s.StartOffset, s.Length, s.Problem.Message))
                .ToList();
        }
    }

    // ---- Gutter marks & Pause/Continue anchors ----

    public void ClearStatementMarks() => _gutterMargin?.Clear();

    public void ClearStatementMarksFrom(int offset) => _gutterMargin?.ClearFrom(offset);

    public void SetStatementMark(int offset, StatementMarkKind kind, string? message = null) =>
        _gutterMargin?.SetMark(offset, kind, message);

    public IReadOnlyList<(int Line, StatementMarkKind Kind)> VisibleStatementMarks =>
        _gutterMargin?.VisibleMarks ?? [];

    public void BeginPauseEdit(int start, int length)
    {
        if (Document is not { } document)
            return;
        var clampedStart = Math.Clamp(start, 0, document.TextLength);
        var clampedEnd = Math.Clamp(clampedStart + Math.Max(0, length), 0, document.TextLength);
        _pauseStart = document.CreateAnchor(clampedStart);
        _pauseStart.MovementType = AnchorMovementType.BeforeInsertion;
        _pauseEnd = document.CreateAnchor(clampedEnd);
        _pauseEnd.MovementType = AnchorMovementType.AfterInsertion;
    }

    public string? ReadPausedStatementText()
    {
        if (Document is not { } document || _pauseStart is null || _pauseEnd is null
            || _pauseStart.IsDeleted || _pauseEnd.IsDeleted)
            return null;
        var start = Math.Clamp(_pauseStart.Offset, 0, document.TextLength);
        var end = Math.Clamp(_pauseEnd.Offset, start, document.TextLength);
        return document.GetText(start, end - start);
    }

    public void EndPauseEdit()
    {
        _pauseStart = null;
        _pauseEnd = null;
    }

    public void SetContinueAnchor(int offset)
    {
        if (Document is not { } document)
            return;
        var anchor = document.CreateAnchor(Math.Clamp(offset, 0, document.TextLength));
        anchor.SurviveDeletion = false;
        anchor.MovementType = AnchorMovementType.AfterInsertion;
        _continueAnchor = anchor;
    }

    public (int Offset, int Line, int Column)? GetContinuePosition()
    {
        if (Document is not { } document || _continueAnchor is not { IsDeleted: false } anchor)
            return null;
        var offset = Math.Clamp(anchor.Offset, 0, document.TextLength);
        var loc = document.GetLocation(offset);
        return (offset, loc.Line, loc.Column);
    }

    public void ClearContinueAnchor() => _continueAnchor = null;

    // Moves the caret to the next (or previous) problem shown, round to the first (or last).
    public void GoToProblem(bool forward)
    {
        var problems = VisibleProblems;
        if (problems.Count == 0)
            return;
        var caret = CaretOffset;
        var target = forward
            ? problems.FirstOrDefault(problem => problem.Offset > caret, problems[0])
            : problems.LastOrDefault(problem => problem.Offset < caret, problems[^1]);
        CaretOffset = target.Offset;
        TextArea.Caret.BringCaretToView();
        TextArea.Focus();
    }

    private void OnMouseHover(object sender, MouseEventArgs e)
    {
        if (GetPositionFromPoint(e.GetPosition(this)) is not { } position || Document is null)
            return;
        var offset = Document.GetOffset(position.Location);
        var problem = _scriptProblems?.FindSegmentsContaining(offset).FirstOrDefault(segment => !segment.IsHidden)
            ?? _problems?.FindSegmentsContaining(offset).FirstOrDefault(segment => !segment.IsHidden);

        // A problem's message comes first; otherwise a paused debug run shows the variable value,
        // or the cached schema outline shows hover info for the object under the pointer.
        var content = problem?.Problem.Message ?? DebugValueAt(offset) ?? HoverInfoAt(offset);
        if (content is null)
            return;
        _problemTip.PlacementTarget = this;
        _problemTip.Content = content;
        _problemTip.IsOpen = true;
        e.Handled = true;
    }

    private string? HoverInfoAt(int offset) =>
        Document is { } document && CurrentOutline?.Invoke() is { } outline
            ? SqlHoverInfo.Describe(document.Text, offset, outline, Tokens)
            : null;

    // "NAME = value" for a name (or :name) under the offset that the debug run knows; null otherwise.
    private string? DebugValueAt(int offset)
    {
        if (DebugValueLookup is not { } lookup || Document is null)
            return null;
        var tokens = Tokens;
        var t = FirstTokenAfter(tokens, offset);
        if (t >= tokens.Count || tokens[t].Start > offset || tokens[t].Kind is not (SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Parameter))
            return null;

        var name = Document.GetText(tokens[t].Start, tokens[t].Length).TrimStart(':').Trim('"');
        return name.Length > 0 && lookup(name) is { } value ? $"{name} = {value}" : null;
    }

    private void HideEditedProblems(int changeOffset)
    {
        HideIn(_problems, changeOffset);
        HideIn(_scriptProblems, changeOffset);
    }

    private static void HideIn(TextSegmentCollection<ProblemSegment>? segments, int changeOffset)
    {
        if (segments is null)
            return;
        foreach (var segment in segments)
        {
            // Replacing or deleting text can remove a statement boundary; a deleted anchor has no offset.
            if (!segment.IsHidden && (segment.StatementStart.IsDeleted || segment.StatementEnd.IsDeleted
                || segment.StatementStart.Offset <= changeOffset && changeOffset <= segment.StatementEnd.Offset))
                segment.IsHidden = true;
        }
    }

    public SearchPanel SearchPanel { get; }

    public event EventHandler? BookmarkLinesChanged;

    public IReadOnlyList<int> BookmarkLines
    {
        get => _bookmarkMargin?.Lines ?? [];
        set => _bookmarkMargin?.SetLines(value);
    }

    internal bool GoToLine(int number)
    {
        if (Document is not { } document || number < 1 || number > document.LineCount)
            return false;
        MultiCursor.Clear();
        TextArea.ClearSelection();
        CaretOffset = document.GetLineByNumber(number).Offset;
        TextArea.Caret.BringCaretToView();
        TextArea.Focus();
        return true;
    }

    private void OpenGoToLine()
    {
        if (Document is not { } document)
            return;
        var dialog = new GoToLineDialog(TextArea.Caret.Line, document.LineCount) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
            GoToLine(dialog.Line);
    }

    internal void ToggleBookmark() => _bookmarkMargin?.Toggle(TextArea.Caret.Line);

    internal void GoToBookmark(bool forward)
    {
        var lines = BookmarkLines;
        if (lines.Count == 0)
            return;
        var current = TextArea.Caret.Line;
        var target = forward
            ? lines.FirstOrDefault(line => line > current, lines[0])
            : lines.LastOrDefault(line => line < current, lines[^1]);
        GoToLine(target);
    }

    private void ReplaceLineNumberSeparator()
    {
        var margins = TextArea.LeftMargins;
        _gutterMargin = new ScriptGutterMargin(this);
        for (var i = margins.Count - 1; i >= 0; i--)
        {
            if (margins[i] is System.Windows.Shapes.Line)
                margins[i] = _gutterMargin;
        }
        margins.Insert(0, new FrameworkElement { Width = 8 });

        // The breakpoint strip, left of the line numbers; it takes room only in the editors of routines.
        _breakpointMargin = new BreakpointMargin(this) { Visibility = Visibility.Collapsed };
        _breakpointMargin.ToggleRequested += (_, line) => BreakpointToggleRequested?.Invoke(this, line);
        _breakpointMargin.EditRequested += (_, request) => BreakpointEditRequested?.Invoke(this, request);
        _breakpointMargin.LinesChanged += (_, _) => BreakpointLinesChanged?.Invoke(this, EventArgs.Empty);
        margins.Insert(1, _breakpointMargin);

        _bookmarkMargin = new BookmarkMargin(this) { Visibility = Visibility.Collapsed };
        _bookmarkMargin.LinesChanged += (_, _) => BookmarkLinesChanged?.Invoke(this, EventArgs.Empty);
        margins.Insert(2, _bookmarkMargin);
    }

    // ---- Debugger ----

    private BreakpointMargin? _breakpointMargin;

    // Whether the breakpoint strip shows (the editors of procedures and triggers; not the SQL tabs).
    public bool ShowBreakpoints
    {
        get => _breakpointMargin?.Visibility == Visibility.Visible;
        set
        {
            if (_breakpointMargin is not null)
                _breakpointMargin.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // The 1-based lines that have a breakpoint. They move with the text; BreakpointLinesChanged says when they did.
    public IReadOnlyList<int> BreakpointLines
    {
        get => _breakpointMargin?.Lines ?? [];
        set => _breakpointMargin?.SetLines(value);
    }

    // The full breakpoint records (enabled, condition, hit count, log message).
    public IReadOnlyList<Breakpoint> Breakpoints
    {
        get => _breakpointMargin?.Breakpoints ?? [];
        set => _breakpointMargin?.SetBreakpoints(value);
    }

    public event EventHandler? BreakpointLinesChanged;

    // The gutter was clicked on a line: the owner decides where the breakpoint lands and sets BreakpointLines.
    public event EventHandler<int>? BreakpointToggleRequested;

    // The gutter context menu asked to add/edit a conditional breakpoint or logpoint.
    public event EventHandler<(int Line, string Mode)>? BreakpointEditRequested;

    // The statements a debug run marks: the one it is at and the callers'. Null when there is no run.
    public DebugPresentation? Presentation
    {
        get;
        set
        {
            if (Equals(field, value))
                return;
            field = value;
            TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            _breakpointMargin?.InvalidateVisual();
        }
    }

    // The value of a variable of the statement the run is at, by name; set while a run shows this editor (the hover reads it).
    public Func<string, string?>? DebugValueLookup { get; set; }

    // The tokens of the whole text, read again after each change (lexing is linear and fast).
    public IReadOnlyList<SqlToken> Tokens => _tokens ??= SqlLexer.Tokenize(Document?.Text ?? string.Empty);

    // Marks the token at this offset with a wavy underline (Firebird's error position), until the
    // text changes. Null for none.
    public int? ErrorOffset
    {
        get;
        set
        {
            field = value;
            TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        }
    }

    // Comments the selected lines (or the caret's) out with "-- ", or back in when all of them
    // already are. One undo step.
    public void ToggleComment()
    {
        if (Document is null || IsReadOnly)
            return;
        if (MultiCursor.ToggleComments())
            return;
        var selection = TextArea.Selection;
        var (start, end) = selection.IsEmpty
            ? (CaretOffset, CaretOffset)
            : (selection.SurroundingSegment.Offset, selection.SurroundingSegment.EndOffset);
        SqlEditing.ToggleLineComments(Document, start, end);
    }

    private void WatchDocument()
    {
        CloseParameterInfo();
        _tokens = null;
        ErrorOffset = null;
        _problems = null;
        _scriptProblems = null;
        _pauseStart = null;
        _pauseEnd = null;
        _continueAnchor = null;
        _gutterMargin?.Clear();
        _breakpointMargin?.SetLines([]);
        if (Document is not null)
        {
            Document.Changed -= OnDocumentChanged;
            Document.Changed += OnDocumentChanged;
        }
        FindBrackets();
        SyncFoldingManager();
    }

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        MultiCursor.Clear();
        _tokens = null;
        ErrorOffset = null;
        HideEditedProblems(e.Offset);
        // An opened or closed comment or string recolours everything after it.
        var view = TextArea.TextView;
        var length = Document.TextLength - e.Offset;
        if (length > 0)
            view.Redraw(e.Offset, length);
        ScheduleFoldingUpdate();
    }

    // The bracket next to the caret and its pair; brackets in strings and comments do not count.
    private void FindBrackets()
    {
        var previous = _brackets;
        _brackets = Document is null ? null : SqlEditing.MatchingBrackets(Document.Text, Tokens, CaretOffset);
        if (previous != _brackets)
            TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    // ---- Colours (set by the theme) ----

    public static readonly DependencyProperty KeywordBrushProperty = BrushProperty(nameof(KeywordBrush));
    public static readonly DependencyProperty TypeBrushProperty = BrushProperty(nameof(TypeBrush));
    public static readonly DependencyProperty FunctionBrushProperty = BrushProperty(nameof(FunctionBrush));
    public static readonly DependencyProperty StringBrushProperty = BrushProperty(nameof(StringBrush));
    public static readonly DependencyProperty NumberBrushProperty = BrushProperty(nameof(NumberBrush));
    public static readonly DependencyProperty CommentBrushProperty = BrushProperty(nameof(CommentBrush));
    public static readonly DependencyProperty ParameterBrushProperty = BrushProperty(nameof(ParameterBrush));
    public static readonly DependencyProperty OperatorBrushProperty = BrushProperty(nameof(OperatorBrush));
    public static readonly DependencyProperty ErrorBrushProperty = BrushProperty(nameof(ErrorBrush));
    public static readonly DependencyProperty BracketMatchBrushProperty = BrushProperty(nameof(BracketMatchBrush));
    public static readonly DependencyProperty IndentGuideBrushProperty = BrushProperty(nameof(IndentGuideBrush));

    public static readonly DependencyProperty CurrentLineBrushProperty = DependencyProperty.Register(
        nameof(CurrentLineBrush), typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, e) =>
        {
            // The caret's line is a band without a border (a pen of the band's own colour, zero wide).
            var view = ((SqlTextEditor)d).TextArea.TextView;
            view.CurrentLineBackground = (Brush?)e.NewValue;
            view.CurrentLineBorder = new Pen((Brush?)e.NewValue, 0);
        }));

    public static readonly DependencyProperty SelectionBrushProperty = DependencyProperty.Register(
        nameof(SelectionBrush), typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, e) => ((SqlTextEditor)d).TextArea.SelectionBrush = (Brush?)e.NewValue));

    public static readonly DependencyProperty CaretBrushProperty = DependencyProperty.Register(
        nameof(CaretBrush), typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, e) => ((SqlTextEditor)d).TextArea.Caret.CaretBrush = (Brush?)e.NewValue));

    public static readonly DependencyProperty RunningMarkBrushProperty = MarkBrushProperty(nameof(RunningMarkBrush));
    public static readonly DependencyProperty SuccessMarkBrushProperty = MarkBrushProperty(nameof(SuccessMarkBrush));
    public static readonly DependencyProperty WarningMarkBrushProperty = MarkBrushProperty(nameof(WarningMarkBrush));
    public static readonly DependencyProperty ErrorMarkBrushProperty = MarkBrushProperty(nameof(ErrorMarkBrush));

    public Brush? KeywordBrush { get => (Brush?)GetValue(KeywordBrushProperty); set => SetValue(KeywordBrushProperty, value); }
    public Brush? TypeBrush { get => (Brush?)GetValue(TypeBrushProperty); set => SetValue(TypeBrushProperty, value); }
    public Brush? FunctionBrush { get => (Brush?)GetValue(FunctionBrushProperty); set => SetValue(FunctionBrushProperty, value); }
    public Brush? StringBrush { get => (Brush?)GetValue(StringBrushProperty); set => SetValue(StringBrushProperty, value); }
    public Brush? NumberBrush { get => (Brush?)GetValue(NumberBrushProperty); set => SetValue(NumberBrushProperty, value); }
    public Brush? CommentBrush { get => (Brush?)GetValue(CommentBrushProperty); set => SetValue(CommentBrushProperty, value); }
    public Brush? ParameterBrush { get => (Brush?)GetValue(ParameterBrushProperty); set => SetValue(ParameterBrushProperty, value); }
    public Brush? OperatorBrush { get => (Brush?)GetValue(OperatorBrushProperty); set => SetValue(OperatorBrushProperty, value); }
    public Brush? ErrorBrush { get => (Brush?)GetValue(ErrorBrushProperty); set => SetValue(ErrorBrushProperty, value); }
    public Brush? BracketMatchBrush { get => (Brush?)GetValue(BracketMatchBrushProperty); set => SetValue(BracketMatchBrushProperty, value); }
    public Brush? IndentGuideBrush { get => (Brush?)GetValue(IndentGuideBrushProperty); set => SetValue(IndentGuideBrushProperty, value); }
    public Brush? CurrentLineBrush { get => (Brush?)GetValue(CurrentLineBrushProperty); set => SetValue(CurrentLineBrushProperty, value); }
    public Brush? SelectionBrush { get => (Brush?)GetValue(SelectionBrushProperty); set => SetValue(SelectionBrushProperty, value); }
    public Brush? CaretBrush { get => (Brush?)GetValue(CaretBrushProperty); set => SetValue(CaretBrushProperty, value); }
    public Brush? RunningMarkBrush { get => (Brush?)GetValue(RunningMarkBrushProperty); set => SetValue(RunningMarkBrushProperty, value); }
    public Brush? SuccessMarkBrush { get => (Brush?)GetValue(SuccessMarkBrushProperty); set => SetValue(SuccessMarkBrushProperty, value); }
    public Brush? WarningMarkBrush { get => (Brush?)GetValue(WarningMarkBrushProperty); set => SetValue(WarningMarkBrushProperty, value); }
    public Brush? ErrorMarkBrush { get => (Brush?)GetValue(ErrorMarkBrushProperty); set => SetValue(ErrorMarkBrushProperty, value); }

    public static readonly DependencyProperty BreakpointBrushProperty = DebugMarkBrushProperty(nameof(BreakpointBrush));
    public static readonly DependencyProperty DebugArrowBrushProperty = DebugMarkBrushProperty(nameof(DebugArrowBrush));
    public static readonly DependencyProperty CurrentStatementBrushProperty = DebugBandBrushProperty(nameof(CurrentStatementBrush));
    public static readonly DependencyProperty CallerStatementBrushProperty = DebugBandBrushProperty(nameof(CallerStatementBrush));

    public Brush? BreakpointBrush { get => (Brush?)GetValue(BreakpointBrushProperty); set => SetValue(BreakpointBrushProperty, value); }
    public Brush? DebugArrowBrush { get => (Brush?)GetValue(DebugArrowBrushProperty); set => SetValue(DebugArrowBrushProperty, value); }
    public Brush? CurrentStatementBrush { get => (Brush?)GetValue(CurrentStatementBrushProperty); set => SetValue(CurrentStatementBrushProperty, value); }
    public Brush? CallerStatementBrush { get => (Brush?)GetValue(CallerStatementBrushProperty); set => SetValue(CallerStatementBrushProperty, value); }

    private static DependencyProperty DebugMarkBrushProperty(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, _) => ((SqlTextEditor)d)._breakpointMargin?.InvalidateVisual()));

    private static DependencyProperty DebugBandBrushProperty(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, _) => ((SqlTextEditor)d).TextArea.TextView.InvalidateLayer(KnownLayer.Background)));

    private static DependencyProperty BrushProperty(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, _) => ((SqlTextEditor)d).TextArea.TextView.Redraw()));

    // Whether the line numbers show. AvalonEdit's own ShowLineNumbers rebuilds the whole gutter when it changes and would
    // drop the statement marks, the breakpoint strip and the spacing set up in ReplaceLineNumberSeparator, so this hides
    // just the numbers.
    public static readonly DependencyProperty LineNumbersVisibleProperty = DependencyProperty.Register(
        nameof(LineNumbersVisible), typeof(bool), typeof(SqlTextEditor),
        new PropertyMetadata(true, (d, e) =>
        {
            foreach (var margin in ((SqlTextEditor)d).TextArea.LeftMargins.OfType<LineNumberMargin>())
                margin.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
        }));

    public bool LineNumbersVisible
    {
        get => (bool)GetValue(LineNumbersVisibleProperty);
        set => SetValue(LineNumbersVisibleProperty, value);
    }

    public static readonly DependencyProperty ShowWhitespaceProperty = DependencyProperty.Register(
        nameof(ShowWhitespace), typeof(bool), typeof(SqlTextEditor),
        new PropertyMetadata(false, (d, e) =>
        {
            var options = ((SqlTextEditor)d).Options;
            options.ShowSpaces = options.ShowTabs = options.ShowEndOfLine = (bool)e.NewValue;
        }));

    public bool ShowWhitespace
    {
        get => (bool)GetValue(ShowWhitespaceProperty);
        set => SetValue(ShowWhitespaceProperty, value);
    }

    public static readonly DependencyProperty AutoCloseBracketsProperty = DependencyProperty.Register(
        nameof(AutoCloseBrackets), typeof(bool), typeof(SqlTextEditor),
        new PropertyMetadata(true));

    public bool AutoCloseBrackets
    {
        get => (bool)GetValue(AutoCloseBracketsProperty);
        set => SetValue(AutoCloseBracketsProperty, value);
    }

    public static readonly DependencyProperty LiveKeywordCasingProperty = DependencyProperty.Register(
        nameof(LiveKeywordCasing), typeof(bool), typeof(SqlTextEditor),
        new PropertyMetadata(false));

    public bool LiveKeywordCasing
    {
        get => (bool)GetValue(LiveKeywordCasingProperty);
        set => SetValue(LiveKeywordCasingProperty, value);
    }

    public static readonly DependencyProperty LiveKeywordCaseProperty = DependencyProperty.Register(
        nameof(LiveKeywordCase), typeof(KeywordCase), typeof(SqlTextEditor),
        new PropertyMetadata(KeywordCase.Upper));

    public KeywordCase LiveKeywordCase
    {
        get => (KeywordCase)GetValue(LiveKeywordCaseProperty);
        set => SetValue(LiveKeywordCaseProperty, value);
    }

    public static readonly DependencyProperty CodeFoldingProperty = DependencyProperty.Register(
        nameof(CodeFolding), typeof(bool), typeof(SqlTextEditor),
        new PropertyMetadata(true, (d, _) => ((SqlTextEditor)d).SyncFoldingManager()));

    public bool CodeFolding
    {
        get => (bool)GetValue(CodeFoldingProperty);
        set => SetValue(CodeFoldingProperty, value);
    }

    public static readonly DependencyProperty TabSizeProperty = DependencyProperty.Register(
        nameof(TabSize), typeof(int), typeof(SqlTextEditor),
        new PropertyMetadata(4, (d, e) => ((SqlTextEditor)d).Options.IndentationSize = Math.Clamp((int)e.NewValue, 2, 8)));

    public int TabSize
    {
        get => (int)GetValue(TabSizeProperty);
        set => SetValue(TabSizeProperty, value);
    }

    public static readonly DependencyProperty InsertSpacesProperty = DependencyProperty.Register(
        nameof(InsertSpaces), typeof(bool), typeof(SqlTextEditor),
        new PropertyMetadata(true, (d, e) => ((SqlTextEditor)d).Options.ConvertTabsToSpaces = (bool)e.NewValue));

    public bool InsertSpaces
    {
        get => (bool)GetValue(InsertSpacesProperty);
        set => SetValue(InsertSpacesProperty, value);
    }

    private void SyncFoldingManager()
    {
        if (_foldingManager is not null)
        {
            FoldingManager.Uninstall(_foldingManager);
            _foldingManager = null;
        }

        if (!CodeFolding || TextArea is null || Document is null)
            return;

        _foldingManager = FoldingManager.Install(TextArea);
        UpdateFoldingsNow();
    }

    private void ScheduleFoldingUpdate()
    {
        if (!CodeFolding || _foldingManager is null)
            return;

        if (_foldingTimer is null)
        {
            _foldingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _foldingTimer.Tick += (_, _) =>
            {
                _foldingTimer.Stop();
                UpdateFoldingsNow();
            };
        }

        _foldingTimer.Stop();
        _foldingTimer.Start();
    }

    private void UpdateFoldingsNow()
    {
        if (_foldingManager is not null && Document is not null && CodeFolding)
            _foldingManager.UpdateFoldings(SqlFoldingStrategy.CreateFoldings(Document), -1);
    }

    public static readonly DependencyProperty CodeLigaturesProperty = DependencyProperty.Register(
        nameof(CodeLigatures), typeof(bool), typeof(SqlTextEditor),
        new PropertyMetadata(false, (d, _) => ((SqlTextEditor)d).TextArea.TextView.Redraw()));

    public bool CodeLigatures
    {
        get => (bool)GetValue(CodeLigaturesProperty);
        set => SetValue(CodeLigaturesProperty, value);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsReadOnlyProperty && IsReadOnly)
            MultiCursor?.Clear();
        if (e.Property == ForegroundProperty)
            TextArea.TextView.Redraw();
    }

    private static DependencyProperty MarkBrushProperty(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, _) =>
        {
            var editor = (SqlTextEditor)d;
            editor._gutterMargin?.InvalidateVisual();
            editor._bookmarkMargin?.InvalidateVisual();
        }));

    public Brush? BrushFor(SqlTokenKind kind) => kind switch
    {
        SqlTokenKind.Keyword => KeywordBrush,
        SqlTokenKind.Type or SqlTokenKind.BuiltIn => TypeBrush,
        SqlTokenKind.Function => FunctionBrush,
        SqlTokenKind.String => StringBrush,
        SqlTokenKind.Number => NumberBrush,
        SqlTokenKind.Comment => CommentBrush,
        SqlTokenKind.Parameter => ParameterBrush,
        SqlTokenKind.Operator => OperatorBrush,
        _ => null, // Names keep the editor's Foreground (Text.Primary).
    };

    // Index of the first token that ends after offset.
    private static int FirstTokenAfter(IReadOnlyList<SqlToken> tokens, int offset)
    {
        int low = 0, high = tokens.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (tokens[middle].End <= offset)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private sealed class CodeTypography(bool enabled) : DefaultTextRunTypographyProperties
    {
        public override bool ContextualAlternates => enabled;
        public override bool StandardLigatures => enabled;
        public override bool ContextualLigatures => enabled;
    }

    private sealed class Colorizer(SqlTextEditor editor) : DocumentColorizingTransformer
    {
        private static readonly CodeTypography LigaturesOn = new(true);
        private static readonly CodeTypography LigaturesOff = new(false);

        protected override void ColorizeLine(DocumentLine line)
        {
            if (line.Length > 0)
                ChangeLinePart(line.Offset, line.EndOffset, element =>
                    element.TextRunProperties.SetTypographyProperties(editor.CodeLigatures ? LigaturesOn : LigaturesOff));
            var tokens = editor.Tokens;
            var hovered = editor._hoveredSymbol;
            for (var t = FirstTokenAfter(tokens, line.Offset); t < tokens.Count && tokens[t].Start < line.EndOffset; t++)
            {
                var token = tokens[t];
                var brush = editor.BrushFor(token.Kind);
                var isHovered = hovered is { } h && token.Start == h.Start && token.Length == h.Length;
                if (brush is null && !isHovered)
                    continue;
                var start = Math.Max(token.Start, line.Offset);
                var tokenEnd = token.End;
                // Keep adjacent operator characters in one text run so the selected font can
                // shape multi-character operators such as >= and != as a ligature.
                if (token.Kind == SqlTokenKind.Operator && !isHovered)
                {
                    while (t + 1 < tokens.Count && tokens[t + 1].Kind == SqlTokenKind.Operator
                        && tokens[t + 1].Start == tokenEnd && tokenEnd < line.EndOffset)
                        tokenEnd = tokens[++t].End;
                }
                var end = Math.Min(tokenEnd, line.EndOffset);
                if (end > start)
                {
                    ChangeLinePart(start, end, element =>
                    {
                        if (brush is not null)
                            element.TextRunProperties.SetForegroundBrush(brush);
                        if (isHovered)
                            element.TextRunProperties.SetTextDecorations(TextDecorations.Underline);
                    });
                }
            }
        }
    }

    // Thin vertical lines at each indentation step of the leading spaces.
    private sealed class IndentGuides(SqlTextEditor editor) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (editor.IndentGuideBrush is not { } brush || editor.Document is not { } document)
                return;
            var pen = new Pen(brush, 1);
            pen.Freeze();
            var step = editor.Options.IndentationSize;
            var width = textView.WideSpaceWidth;
            foreach (var visualLine in textView.VisualLines)
            {
                var line = visualLine.FirstDocumentLine;
                var indent = 0;
                for (var i = line.Offset; i < line.EndOffset; i++)
                {
                    var c = document.GetCharAt(i);
                    if (c == ' ')
                        indent++;
                    else if (c == '\t')
                        indent += step - indent % step;
                    else
                        break;
                }
                var top = visualLine.VisualTop - textView.ScrollOffset.Y;
                for (var column = step; column < indent; column += step)
                {
                    var x = Math.Round(column * width - textView.ScrollOffset.X) + 0.5;
                    drawingContext.DrawLine(pen, new Point(x, top), new Point(x, top + visualLine.Height));
                }
            }
        }
    }

    // The bracket pair at the caret, and the wavy underline under Firebird's error position.
    private sealed class Markers(SqlTextEditor editor) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (editor.Document is not { } document)
                return;

            if (editor._brackets is var (open, close) && editor.BracketMatchBrush is { } bracketBrush)
            {
                var builder = new BackgroundGeometryBuilder { CornerRadius = 2, AlignToWholePixels = true };
                builder.AddSegment(textView, new TextSegment { StartOffset = open, Length = 1 });
                builder.CloseFigure();
                builder.AddSegment(textView, new TextSegment { StartOffset = close, Length = 1 });
                if (builder.CreateGeometry() is { } geometry)
                    drawingContext.DrawGeometry(bracketBrush, null, geometry);
            }

            if (editor._problems is { } problems && editor.ErrorBrush is { } problemBrush)
            {
                var pen = new Pen(problemBrush, 1);
                pen.Freeze();
                foreach (var problem in problems)
                {
                    if (problem.IsHidden || problem.EndOffset > document.TextLength)
                        continue;
                    foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, problem))
                        DrawWave(drawingContext, pen, rect.Left, rect.Right, rect.Bottom - 1);
                }
            }

            if (editor._scriptProblems is { } scriptProblems && editor.ErrorBrush is { } scriptErrorBrush)
            {
                var pen = new Pen(scriptErrorBrush, 1);
                pen.Freeze();
                foreach (var problem in scriptProblems)
                {
                    if (problem.IsHidden || problem.EndOffset > document.TextLength)
                        continue;
                    foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, problem))
                        DrawWave(drawingContext, pen, rect.Left, rect.Right, rect.Bottom - 1);
                }
            }

            if (editor.ErrorOffset is { } offset && editor.ErrorBrush is { } errorBrush && offset <= document.TextLength)
            {
                var tokens = editor.Tokens;
                var t = FirstTokenAfter(tokens, offset);
                var segment = t < tokens.Count && tokens[t].Start <= offset
                    ? new TextSegment { StartOffset = tokens[t].Start, Length = tokens[t].Length }
                    : new TextSegment { StartOffset = Math.Max(0, Math.Min(offset, document.TextLength - 1)), Length = Math.Min(1, document.TextLength) };
                var pen = new Pen(errorBrush, 1);
                pen.Freeze();
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                    DrawWave(drawingContext, pen, rect.Left, rect.Right, rect.Bottom - 1);
            }
        }

        private static void DrawWave(DrawingContext drawingContext, Pen pen, double left, double right, double y)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(new Point(left, y), false, false);
                var up = true;
                for (var x = left + 2; x <= right + 2; x += 2, up = !up)
                    context.LineTo(new Point(x, up ? y - 2 : y), true, true);
            }
            geometry.Freeze();
            drawingContext.DrawGeometry(null, pen, geometry);
        }
    }
}

// Text operations of the SQL editor, kept apart from the control so they can be tested on a
// document alone.
public static class SqlEditing
{
    public static void ToggleLineComments(TextDocument document, int start, int end)
        => ToggleLineComments(document, SelectedLines(document, start, end));

    internal static List<DocumentLine> SelectedLines(TextDocument document, int start, int end)
    {
        var first = document.GetLineByOffset(start);
        var last = document.GetLineByOffset(end);
        // A selection that ends at the start of a line does not include that line.
        if (end > start && last.Offset == end && last.LineNumber > first.LineNumber)
            last = last.PreviousLine;

        var lines = new List<DocumentLine>();
        for (var line = first; line is not null && line.LineNumber <= last.LineNumber; line = line.NextLine)
            lines.Add(line);
        return lines;
    }

    internal static void ToggleLineComments(TextDocument document, List<DocumentLine> lines)
    {
        string TextOf(DocumentLine line) => document.GetText(line.Offset, line.Length);
        var filled = lines.Where(line => !string.IsNullOrWhiteSpace(TextOf(line))).ToList();
        if (filled.Count == 0)
            filled = lines;

        var commented = filled.All(line => TextOf(line).TrimStart().StartsWith("--", StringComparison.Ordinal));
        var indent = filled.Min(line => TextOf(line).Length - TextOf(line).TrimStart().Length);

        document.BeginUpdate();
        try
        {
            // From the last line up, so earlier offsets stay valid.
            foreach (var line in Enumerable.Reverse(filled))
            {
                var text = TextOf(line);
                if (commented)
                {
                    var at = text.Length - text.TrimStart().Length;
                    var length = text.Length > at + 2 && text[at + 2] == ' ' ? 3 : 2;
                    document.Remove(line.Offset + at, length);
                }
                else
                {
                    document.Insert(line.Offset + Math.Min(indent, text.Length), "-- ");
                }
            }
        }
        finally
        {
            document.EndUpdate();
        }
    }

    // The bracket just before or at the caret, and the one that closes or opens it. Null when the
    // caret is not next to a bracket or it has no pair.
    public static (int Open, int Close)? MatchingBrackets(string text, IReadOnlyList<SqlToken> tokens, int caret)
    {
        int? At(int offset)
        {
            if (offset < 0 || offset >= text.Length || text[offset] is not ('(' or ')' or '[' or ']'))
                return null;
            var i = tokens.Count > 0 ? IndexOf(tokens, offset) : -1;
            return i >= 0 && tokens[i].Kind == SqlTokenKind.Operator ? i : null;
        }

        var index = At(caret - 1) ?? At(caret);
        if (index is not { } start)
            return null;

        var bracket = text[tokens[start].Start];
        var (open, close, step) = bracket switch
        {
            '(' => ('(', ')', 1),
            ')' => ('(', ')', -1),
            '[' => ('[', ']', 1),
            _ => ('[', ']', -1),
        };
        var depth = 0;
        for (var t = start; t >= 0 && t < tokens.Count; t += step)
        {
            if (tokens[t].Kind != SqlTokenKind.Operator)
                continue;
            var c = text[tokens[t].Start];
            if (c == open)
                depth += step;
            else if (c == close)
                depth -= step;
            if (depth == 0)
            {
                var a = tokens[start].Start;
                var b = tokens[t].Start;
                return (Math.Min(a, b), Math.Max(a, b));
            }
        }
        return null;
    }

    private static int IndexOf(IReadOnlyList<SqlToken> tokens, int offset)
    {
        int low = 0, high = tokens.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (tokens[middle].Start == offset)
                return middle;
            if (tokens[middle].Start < offset)
                low = middle + 1;
            else
                high = middle - 1;
        }
        return -1;
    }
}
