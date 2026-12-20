using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Shell;
using FireStudio.Bridge;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Features.ObjectEditor;

// Wires a SqlTextEditor inside a ProcedureForm or TriggerForm to its view model: keeps the
// AvalonEdit TextDocument (and undo history) alive across AvalonDock tab rebuilds, syncs text,
// completion, font size/zoom, read-only state and Firebird error positions.
internal sealed class PsqlBodyBinding<TViewModel> where TViewModel : ObjectEditorViewModel
{
    private readonly SqlTextEditor _editor;
    private readonly Func<TViewModel, string> _getBody;
    private readonly Action<TViewModel, string> _setBody;
    private readonly Func<TViewModel, object?> _getState;
    private readonly Action<TViewModel, object?> _setState;
    private readonly Func<TViewModel, double> _getFontSize;
    private readonly Action<TViewModel, double> _setFontSize;
    private readonly Func<TViewModel, bool> _getSuggest;
    private readonly Func<TViewModel, bool> _getReadOnly;
    private readonly Func<TViewModel, string?>? _getTriggerRelation;
    private readonly Action<TViewModel, EventHandler<int>> _subscribeError;
    private readonly Action<TViewModel, EventHandler<int>> _unsubscribeError;
    private readonly Action<TViewModel, EventHandler<(int Start, int Length)>> _subscribeSpanReveal;
    private readonly Action<TViewModel, EventHandler<(int Start, int Length)>> _unsubscribeSpanReveal;

    private TViewModel? _viewModel;
    private IDebuggableDocument? _debuggable;
    private bool _syncing;

    public PsqlBodyBinding(
        SqlTextEditor editor,
        Func<TViewModel, string> getBody,
        Action<TViewModel, string> setBody,
        Func<TViewModel, object?> getState,
        Action<TViewModel, object?> setState,
        Func<TViewModel, double> getFontSize,
        Action<TViewModel, double> setFontSize,
        Func<TViewModel, bool> getSuggest,
        Func<TViewModel, bool> getReadOnly,
        Action<TViewModel, EventHandler<int>> subscribeError,
        Action<TViewModel, EventHandler<int>> unsubscribeError,
        Func<TViewModel, string?>? getTriggerRelation = null,
        Action<TViewModel, EventHandler<(int Start, int Length)>>? subscribeSpanReveal = null,
        Action<TViewModel, EventHandler<(int Start, int Length)>>? unsubscribeSpanReveal = null)
    {
        _editor = editor;
        _getBody = getBody;
        _setBody = setBody;
        _getState = getState;
        _setState = setState;
        _getFontSize = getFontSize;
        _setFontSize = setFontSize;
        _getSuggest = getSuggest;
        _getReadOnly = getReadOnly;
        _subscribeError = subscribeError;
        _unsubscribeError = unsubscribeError;
        _getTriggerRelation = getTriggerRelation;
        _subscribeSpanReveal = subscribeSpanReveal ?? ((vm, h) => vm.SpanRevealRequested += h);
        _unsubscribeSpanReveal = unsubscribeSpanReveal ?? ((vm, h) => vm.SpanRevealRequested -= h);

        _editor.TextChanged += OnEditorTextChanged;
        _editor.TextArea.Caret.PositionChanged += (_, _) => PushCaret();
        _editor.TextArea.SelectionChanged += (_, _) => PushCaret();
        _editor.MultiCursor.Changed += (_, _) => PushCaret();
        _editor.PreviewMouseWheel += OnEditorMouseWheel;

        // The breakpoint strip and the debug run's marks, for editors whose view model is a debuggable document.
        _editor.BreakpointToggleRequested += (_, line) => _debuggable?.ToggleBreakpoint(line);
        _editor.BreakpointEditRequested += (_, req) => (_viewModel as ObjectEditorViewModel)?.RequestBreakpointEdit(req.Line, req.Mode);
        _editor.BreakpointLinesChanged += OnEditorBreakpointLinesChanged;
        _editor.DebugValueLookup = name => _debuggable?.ValueLookup?.Invoke(name);
        _editor.GoToDefinitionRequested += (_, target) =>
            (Window.GetWindow(_editor)?.DataContext as ShellViewModel)?.OpenSymbolDefinition(_viewModel?.Connection, target);
        _editor.FindUsagesRequested += (_, target) =>
            (Window.GetWindow(_editor)?.DataContext as ShellViewModel)?.FindSymbolUsages(_viewModel?.Connection, target);
    }

    public void Attach(TViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _unsubscribeError(_viewModel, OnErrorPositionFound);
            _unsubscribeSpanReveal(_viewModel, OnSpanRevealRequested);
        }
        if (_debuggable is not null)
            _debuggable.RevealRequested -= OnRevealRequested;

        _viewModel = viewModel;
        _debuggable = viewModel as IDebuggableDocument;
        _editor.OutlineSource = viewModel is null ? null : async () => await viewModel.Connection.Schema.GetAsync();
        _editor.CurrentOutline = viewModel is null ? null : () => viewModel.Connection.Schema.Current;
        _editor.TriggerRelation = viewModel is not null && _getTriggerRelation is not null
            ? () => _getTriggerRelation(viewModel)
            : null;
        if (viewModel is null)
            return;

        _syncing = true;
        try
        {
            var body = _getBody(viewModel);
            if (_getState(viewModel) is not TextDocument document || document.Text != body)
            {
                document = new TextDocument(body);
                _setState(viewModel, document);
            }
            _editor.Document = document;
        }
        finally
        {
            _syncing = false;
        }

        ApplyProperties();
        PushCaret();
        _editor.ShowBreakpoints = _debuggable is not null;
        if (_debuggable is not null)
        {
            _editor.Breakpoints = _debuggable.Breakpoints;
            _editor.Presentation = _debuggable.Presentation;
            _debuggable.RevealRequested += OnRevealRequested;
        }
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _subscribeError(viewModel, OnErrorPositionFound);
        _subscribeSpanReveal(viewModel, OnSpanRevealRequested);
    }

    private void PushCaret()
    {
        if (_viewModel is null || _syncing)
            return;
        _viewModel.UpdateCursor(_editor.TextArea.Caret.Line, _editor.TextArea.Caret.Column, _editor.SelectionLength,
            Math.Max(1, _editor.MultiCursor.Ranges.Count));
    }

    private void ApplyProperties()
    {
        if (_viewModel is null)
            return;
        _editor.FontSize = Math.Clamp(_getFontSize(_viewModel), 8, 32);
        _editor.SuggestAsYouType = _getSuggest(_viewModel);
        _editor.IsReadOnly = _getReadOnly(_viewModel);
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_syncing || _viewModel is null)
            return;
        _syncing = true;
        try
        {
            _setBody(_viewModel, _editor.Text);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null)
            return;

        if (e.PropertyName is "Body" or "HeaderSource" or "BodySource" && !_syncing)
        {
            var body = _getBody(_viewModel);
            if (_editor.Text != body)
            {
                _syncing = true;
                try
                {
                    _editor.Document.Replace(0, _editor.Document.TextLength, body);
                }
                finally
                {
                    _syncing = false;
                }
            }
        }
        else if (e.PropertyName is "EditorFontSize" or "SuggestCompletions" or "CanEditBody" or "CanEditDefinition")
        {
            ApplyProperties();
        }
        else if (_debuggable is not null && e.PropertyName == nameof(IDebuggableDocument.Presentation))
        {
            _editor.Presentation = _debuggable.Presentation;
        }
        else if (_debuggable is not null && e.PropertyName == nameof(IDebuggableDocument.Breakpoints) && !_syncing
            && !_editor.Breakpoints.SequenceEqual(_debuggable.Breakpoints))
        {
            _editor.Breakpoints = _debuggable.Breakpoints;
        }
        else if (_debuggable is not null && e.PropertyName == nameof(IDebuggableDocument.BreakpointLines) && !_syncing
            && !_editor.BreakpointLines.SequenceEqual(_debuggable.BreakpointLines))
        {
            _editor.Breakpoints = _debuggable.Breakpoints;
        }
    }

    // The text moved the breakpoints: the view model (and through it the store) follows.
    private void OnEditorBreakpointLinesChanged(object? sender, EventArgs e)
    {
        if (_debuggable is null)
            return;
        _syncing = true;
        try
        {
            _debuggable.Breakpoints = _editor.Breakpoints;
        }
        finally
        {
            _syncing = false;
        }
    }

    // The debugger paused at a statement: scroll to it without moving the caret.
    private void OnRevealRequested(object? sender, int offset)
    {
        if (_editor.Document is not { } document)
            return;
        var location = document.GetLocation(Math.Clamp(offset, 0, document.TextLength));
        _editor.ScrollTo(location.Line, location.Column);
    }

    private void OnEditorMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_viewModel is null || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;
        e.Handled = true;
        var next = Math.Clamp(_getFontSize(_viewModel) + (e.Delta > 0 ? 1 : -1), 8, 32);
        _setFontSize(_viewModel, next);
    }

    private void OnErrorPositionFound(object? sender, int offset)
    {
        if (_editor.Document is not { } document)
            return;
        var clamped = Math.Clamp(offset, 0, document.TextLength);
        _editor.CaretOffset = clamped;
        _editor.ErrorOffset = clamped;
        var location = document.GetLocation(clamped);
        _editor.ScrollTo(location.Line, location.Column);
        _editor.TextArea.Focus();
    }

    private void OnSpanRevealRequested(object? sender, (int Start, int Length) span)
    {
        if (_editor.Document is not { } document)
            return;
        var start = Math.Clamp(span.Start, 0, document.TextLength);
        var length = Math.Clamp(span.Length, 0, document.TextLength - start);
        _editor.Select(start, length);
        _editor.CaretOffset = start + length;
        var location = document.GetLocation(start);
        _editor.ScrollTo(location.Line, location.Column);
        _editor.TextArea.Focus();
    }
}
