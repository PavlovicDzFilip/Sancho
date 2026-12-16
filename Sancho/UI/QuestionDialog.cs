using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace Sancho.UI;

internal sealed class QuestionDialog : Dialog
{
    private readonly IApplication _app;

    public QuestionDialog(IApplication app, string question)
    {
        _app = app;
        Add(new Label { Text = question });
        _app.Keyboard.KeyDown += OnKeyDown;
    }

    internal bool Answer { get; private set; }

    public static bool Ask(IApplication app, string question)
    {
        using var dialog = new QuestionDialog(app, question);
        app.Run(dialog);
        return dialog.Answer;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _app.Keyboard.KeyDown -= OnKeyDown;
        }

        base.Dispose(disposing);
    }

    private void OnKeyDown(object? sender, Key key)
    {
        // MainWindow handles Ctrl+C first and quits from dialogs too, so this dialog leaves it alone.
        if (key.Handled || key == Key.C.WithCtrl || !ReferenceEquals(_app.TopRunnableView, this))
        {
            return;
        }

        key.Handled = true;
        if (key == Key.Y || key == Key.Y.WithShift)
        {
            Answer = true;
            RequestStop();
        }
        else if (key == Key.N || key == Key.N.WithShift || key == Key.Esc)
        {
            RequestStop();
        }
    }
}
