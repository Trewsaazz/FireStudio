using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Shell;
using FireStudio.Bridge;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Features.Debugger;

public partial class PsqlSourceView : UserControl
{
    private PsqlSourceDocumentViewModel? _viewModel;
    private bool _syncing;

    public PsqlSourceView()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
        SourceEditor.BreakpointToggleRequested += (_, line) => (_viewModel as IDebuggableDocument)?.ToggleBreakpoint(line);
        SourceEditor.BreakpointEditRequested += (_, req) => _viewModel?.RequestBreakpointEdit(req.Line, req.Mode);
        SourceEditor.BreakpointLinesChanged += OnEditorBreakpointLinesChanged;
        SourceEditor.DebugValueLookup = name => _viewModel?.ValueLookup?.Invoke(name);
        SourceEditor.TextArea.Caret.PositionChanged += (_, _) => PushCaret();
        SourceEditor.TextArea.SelectionChanged += (_, _) => PushCaret();
        SourceEditor.GoToDefinitionRequested += (_, target) =>
            (Window.GetWindow(this)?.DataContext as ShellViewModel)?.OpenSymbolDefinition(_viewModel?.Connection, target);
        SourceEditor.FindUsagesRequested += (_, target) =>
            (Window.GetWindow(this)?.DataContext as ShellViewModel)?.FindSymbolUsages(_viewModel?.Connection, target);

        DataContextChanged += (_, _) => Attach(DataContext as PsqlSourceDocumentViewModel);
        Loaded += (_, _) => Attach(DataContext as PsqlSourceDocumentViewModel);
        Unloaded += (_, _) => Attach(null);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Window.GetWindow(this)?.DataContext is ShellViewModel shell)
            e.Handled = ObjectEditorView.TryDebugKey(e, shell.Commands);
    }

    private void Attach(PsqlSourceDocumentViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.RevealRequested -= OnRevealRequested;
            _viewModel.ErrorPositionFound -= OnErrorPositionFound;
        }

        _viewModel = viewModel;
        SourceEditor.OutlineSource = viewModel is null
            ? null
            : async () =>
            {
                try
                {
                    return await viewModel.Connection.Schema.GetAsync();
                }
                catch (CoreException)
                {
                    return null;
                }
            };
        SourceEditor.CurrentOutline = viewModel is null ? null : () => viewModel.Connection.Schema.Current;
        if (viewModel is null)
            return;

        SyncText();
        SourceEditor.ShowBreakpoints = viewModel.CanSetBreakpoints;
        SourceEditor.FontSize = Math.Clamp(viewModel.EditorFontSize, 8, 32);
        SourceEditor.Breakpoints = viewModel.Breakpoints;
        SourceEditor.Presentation = viewModel.Presentation;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.RevealRequested += OnRevealRequested;
        viewModel.ErrorPositionFound += OnErrorPositionFound;
        PushCaret();
    }

    private void SyncText()
    {
        if (_viewModel is null)
            return;
        _syncing = true;
        try
        {
            SourceEditor.Document = new TextDocument(_viewModel.Body);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void PushCaret()
    {
        if (_viewModel is null || _syncing)
            return;
        _viewModel.UpdateCursor(SourceEditor.TextArea.Caret.Line, SourceEditor.TextArea.Caret.Column, SourceEditor.SelectionLength);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null)
            return;
        if (e.PropertyName == nameof(PsqlSourceDocumentViewModel.Body))
        {
            SyncText();
        }
        else if (e.PropertyName == nameof(PsqlSourceDocumentViewModel.CanSetBreakpoints))
        {
            SourceEditor.ShowBreakpoints = _viewModel.CanSetBreakpoints;
        }
        else if (e.PropertyName == nameof(PsqlSourceDocumentViewModel.EditorFontSize))
        {
            SourceEditor.FontSize = Math.Clamp(_viewModel.EditorFontSize, 8, 32);
        }
        else if (e.PropertyName == nameof(PsqlSourceDocumentViewModel.Presentation))
        {
            SourceEditor.Presentation = _viewModel.Presentation;
        }
        else if (e.PropertyName == nameof(PsqlSourceDocumentViewModel.Breakpoints) && !_syncing
            && !SourceEditor.Breakpoints.SequenceEqual(_viewModel.Breakpoints))
        {
            SourceEditor.Breakpoints = _viewModel.Breakpoints;
        }
        else if (e.PropertyName == nameof(PsqlSourceDocumentViewModel.BreakpointLines) && !_syncing
            && !SourceEditor.BreakpointLines.SequenceEqual(_viewModel.BreakpointLines))
        {
            SourceEditor.Breakpoints = _viewModel.Breakpoints;
        }
    }

    private void OnEditorBreakpointLinesChanged(object? sender, EventArgs e)
    {
        if (_viewModel is null)
            return;
        _syncing = true;
        try
        {
            _viewModel.Breakpoints = SourceEditor.Breakpoints;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnRevealRequested(object? sender, int offset)
    {
        if (SourceEditor.Document is not { } document)
            return;
        var location = document.GetLocation(Math.Clamp(offset, 0, document.TextLength));
        SourceEditor.ScrollTo(location.Line, location.Column);
    }

    private void OnErrorPositionFound(object? sender, int offset)
    {
        if (SourceEditor.Document is not { } document)
            return;
        var clamped = Math.Clamp(offset, 0, document.TextLength);
        SourceEditor.CaretOffset = clamped;
        SourceEditor.ErrorOffset = clamped;
        var location = document.GetLocation(clamped);
        SourceEditor.ScrollTo(location.Line, location.Column);
    }
}
