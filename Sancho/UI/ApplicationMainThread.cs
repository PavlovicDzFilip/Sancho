using Terminal.Gui.App;

namespace Sancho.UI;

internal sealed class ApplicationMainThread(IApplication app) : IMainThread
{
    public void Post(Action action)
    {
        try
        {
            app.Invoke(action);
        }
        catch (NotInitializedException)
        {
            // Sancho is shutting down and the main loop is gone, so nothing is left to update.
        }
    }
}
