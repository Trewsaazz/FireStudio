using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Resources;
using FireStudio.App.Theming;

namespace FireStudio.App.Shell;

// A themed question with a button per choice, then Cancel (see IDialogService.Choose), optionally
// requiring the user to type an expected string before a dangerous choice is enabled.
public partial class ChoiceDialog : Window
{
    public ChoiceDialog(
        string title,
        string message,
        IReadOnlyList<DialogChoice> choices,
        string? cancelLabel = null,
        string? expectedToType = null)
    {
        InitializeComponent();
        Title = title;
        Message.Text = message;
        CancelLabel = cancelLabel ?? Strings.Dialog_Cancel;

        var hasDanger = choices.Any(choice => choice.Kind == DialogChoiceKind.Danger);
        List<Button> gatedButtons = [];

        for (var i = 0; i < choices.Count; i++)
        {
            var index = i;
            var choice = choices[i];
            var button = new Button { Content = choice.Label, IsDefault = choice.Kind == DialogChoiceKind.Primary };
            if (choice.Kind == DialogChoiceKind.Danger)
                button.SetResourceReference(StyleProperty, "Button.DangerFilled");
            if (expectedToType is not null && (choice.Kind == DialogChoiceKind.Danger || !hasDanger))
            {
                button.IsEnabled = TypedInput.Text == expectedToType;
                gatedButtons.Add(button);
            }
            button.Click += (_, _) =>
            {
                Chosen = index;
                Close();
            };
            Buttons.Children.Add(button);
        }

        if (expectedToType is not null)
        {
            TypedInput.Visibility = Visibility.Visible;
            Placeholder.SetText(TypedInput, string.Format(CultureInfo.CurrentCulture, Strings.Dialog_TypeToConfirmPlaceholder, expectedToType));
            TypedInput.TextChanged += (_, _) =>
            {
                var matches = TypedInput.Text == expectedToType;
                foreach (var button in gatedButtons)
                    button.IsEnabled = matches;
            };
        }

        var cancel = new Button { Content = CancelLabel, IsCancel = true };
        cancel.Click += (_, _) => Close();
        Buttons.Children.Add(cancel);
    }

    public string CancelLabel { get; }

    // The index of the choice clicked; null when cancelled or closed.
    public int? Chosen { get; private set; }
}
