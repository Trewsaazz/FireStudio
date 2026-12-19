using System.Windows.Controls;

namespace FireStudio.App.Features.ObjectEditor;

public partial class FunctionForm : UserControl
{
    private readonly PsqlBodyBinding<FunctionEditorViewModel> _binding;

    public FunctionForm()
    {
        InitializeComponent();
        _binding = new PsqlBodyBinding<FunctionEditorViewModel>(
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

        DataContextChanged += (_, _) => _binding.Attach(DataContext as FunctionEditorViewModel);
        Loaded += (_, _) => _binding.Attach(DataContext as FunctionEditorViewModel);
        Unloaded += (_, _) => _binding.Attach(null);
    }
}
