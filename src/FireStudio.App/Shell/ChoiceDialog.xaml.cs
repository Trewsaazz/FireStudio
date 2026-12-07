using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Resources;

namespace FireStudio.App.Shell;

// A themed question with a button per choice, then Cancel (see IDialogService.Choose).
public partial class ChoiceDialog : Window
{
    public ChoiceDialog(string title, string message, IReadOnlyList<DialogChoice> choices, string? cancelLabel = null)
    {
        InitializeComponent();
        Title = title;
        Message.Text = message;
        CancelLabel = cancelLabel ?? Strings.Dialog_Cancel;

        for (var i = 0; i < choices.Count; i++)
        {
            var index = i;
            var choice = choices[i];
            var button = new Button { Content = choice.Label, IsDefault = choice.Kind == DialogChoiceKind.Primary };
            if (choice.Kind == DialogChoiceKind.Danger)
                button.SetResourceReference(StyleProperty, "Button.DangerFilled");
            button.Click += (_, _) =>
            {
                Chosen = index;
                Close();
            };
            Buttons.Children.Add(button);
        }

        var cancel = new Button { Content = CancelLabel, IsCancel = true };
        cancel.Click += (_, _) => Close();
        Buttons.Children.Add(cancel);
    }

    public string CancelLabel { get; }

    // The index of the choice clicked; null when cancelled or closed.
    public int? Chosen { get; private set; }
}
