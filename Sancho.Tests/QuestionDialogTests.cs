using Sancho.UI;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Time;
using Terminal.Gui.Views;

namespace Sancho.Tests;

public class QuestionDialogTests
{
    private const string Question = "Delete agent Sancho? (y/n)";

    [Fact]
    public void Keys_LowerY_AnswersYesAndCloses()
    {
        var (closed, answer) = Press(Key.Y);

        Assert.True(closed);
        Assert.True(answer);
    }

    [Fact]
    public void Keys_UpperY_AnswersYesAndCloses()
    {
        var (closed, answer) = Press(Key.Y.WithShift);

        Assert.True(closed);
        Assert.True(answer);
    }

    [Fact]
    public void Keys_LowerN_AnswersNoAndCloses()
    {
        var (closed, answer) = Press(Key.N);

        Assert.True(closed);
        Assert.False(answer);
    }

    [Fact]
    public void Keys_UpperN_AnswersNoAndCloses()
    {
        var (closed, answer) = Press(Key.N.WithShift);

        Assert.True(closed);
        Assert.False(answer);
    }

    [Fact]
    public void Keys_Esc_AnswersNoAndCloses()
    {
        var (closed, answer) = Press(Key.Esc);

        Assert.True(closed);
        Assert.False(answer);
    }

    [Fact]
    public void Keys_OtherKey_LeavesTheDialogOpen()
    {
        var (closed, answer) = Press(Key.X);

        Assert.False(closed);
        Assert.False(answer);
    }

    [Fact]
    public void Keys_Enter_LeavesTheDialogOpen()
    {
        var (closed, answer) = Press(Key.Enter);

        Assert.False(closed);
        Assert.False(answer);
    }

    [Fact]
    public void Layout_At120By30_ShowsTheWholeQuestion()
    {
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        using var window = new Window();
        using var dialog = new QuestionDialog(app, Question);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.LayoutAndDraw(true);

        Assert.Contains(Question, app.Driver!.ToString()!);
        app.End(dialogSession!);
        app.End(windowSession!);
    }

    private static (bool Closed, bool Answer) Press(Key key)
    {
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new QuestionDialog(app, Question);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(key);
        var result = (dialog.StopRequested, dialog.Answer);

        app.End(dialogSession!);
        app.End(windowSession!);
        return result;
    }
}
