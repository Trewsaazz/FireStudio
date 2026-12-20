using System.Windows.Controls;

namespace FireStudio.App.Features.ObjectEditor;

public partial class PackageForm : UserControl
{
    private readonly PsqlBodyBinding<PackageEditorViewModel> _headerBinding;
    private readonly PsqlBodyBinding<PackageEditorViewModel> _bodyBinding;

    public PackageForm()
    {
        InitializeComponent();
        _headerBinding = new PsqlBodyBinding<PackageEditorViewModel>(
            HeaderEditor,
            vm => vm.HeaderSource,
            (vm, text) => vm.HeaderSource = text,
            vm => vm.HeaderEditorState,
            (vm, state) => vm.HeaderEditorState = state,
            vm => vm.EditorFontSize,
            (vm, size) => vm.EditorFontSize = size,
            vm => vm.SuggestCompletions,
            _ => false,
            (vm, handler) => vm.HeaderErrorPositionFound += handler,
            (vm, handler) => vm.HeaderErrorPositionFound -= handler,
            subscribeSpanReveal: (vm, handler) => vm.HeaderSpanRevealRequested += handler,
            unsubscribeSpanReveal: (vm, handler) => vm.HeaderSpanRevealRequested -= handler);

        _bodyBinding = new PsqlBodyBinding<PackageEditorViewModel>(
            BodyEditor,
            vm => vm.BodySource,
            (vm, text) => vm.BodySource = text,
            vm => vm.BodyEditorState,
            (vm, state) => vm.BodyEditorState = state,
            vm => vm.EditorFontSize,
            (vm, size) => vm.EditorFontSize = size,
            vm => vm.SuggestCompletions,
            vm => !vm.IncludeBody,
            (vm, handler) => vm.BodyErrorPositionFound += handler,
            (vm, handler) => vm.BodyErrorPositionFound -= handler,
            subscribeSpanReveal: (vm, handler) => vm.BodySpanRevealRequested += handler,
            unsubscribeSpanReveal: (vm, handler) => vm.BodySpanRevealRequested -= handler);

        DataContextChanged += (_, _) => Attach(DataContext as PackageEditorViewModel);
        Loaded += (_, _) => Attach(DataContext as PackageEditorViewModel);
        Unloaded += (_, _) => Attach(null);
    }

    private void Attach(PackageEditorViewModel? vm)
    {
        _headerBinding.Attach(vm);
        _bodyBinding.Attach(vm);
    }
}
