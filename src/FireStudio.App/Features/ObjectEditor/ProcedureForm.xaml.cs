using System.Windows.Controls;

namespace FireStudio.App.Features.ObjectEditor;

public partial class ProcedureForm : UserControl
{
    private readonly PsqlBodyBinding<ProcedureEditorViewModel> _binding;

    public ProcedureForm()
    {
        InitializeComponent();
        _binding = new PsqlBodyBinding<ProcedureEditorViewModel>(
            BodyEditor,
            vm => vm.Body,
            (vm, text) => vm.Body = text,
            vm => vm.BodyEditorState,
            (vm, state) => vm.BodyEditorState = state,
            vm => vm.EditorFontSize,
            (vm, size) => vm.EditorFontSize = size,
            vm => vm.SuggestCompletions,
            vm => !vm.CanEditBody,
            (vm, handler) => vm.ErrorPositionFound += handler,
            (vm, handler) => vm.ErrorPositionFound -= handler);

        DataContextChanged += (_, _) => _binding.Attach(DataContext as ProcedureEditorViewModel);
        Loaded += (_, _) => _binding.Attach(DataContext as ProcedureEditorViewModel);
        Unloaded += (_, _) => _binding.Attach(null);
    }
}
