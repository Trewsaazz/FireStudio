using System.Windows.Controls;

namespace FireStudio.App.Features.ObjectEditor;

public partial class TriggerForm : UserControl
{
    private readonly PsqlBodyBinding<TriggerEditorViewModel> _binding;

    public TriggerForm()
    {
        InitializeComponent();
        _binding = new PsqlBodyBinding<TriggerEditorViewModel>(
            BodyEditor,
            vm => vm.Body,
            (vm, text) => vm.Body = text,
            vm => vm.BodyEditorState,
            (vm, state) => vm.BodyEditorState = state,
            vm => vm.EditorFontSize,
            (vm, size) => vm.EditorFontSize = size,
            vm => vm.SuggestCompletions,
            vm => !vm.CanEditDefinition,
            (vm, handler) => vm.ErrorPositionFound += handler,
            (vm, handler) => vm.ErrorPositionFound -= handler,
            vm => vm.IsDmlKind ? vm.Table : null);

        DataContextChanged += (_, _) => _binding.Attach(DataContext as TriggerEditorViewModel);
        Loaded += (_, _) => _binding.Attach(DataContext as TriggerEditorViewModel);
        Unloaded += (_, _) => _binding.Attach(null);
    }
}
