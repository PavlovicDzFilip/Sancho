namespace Sancho.Tests;

internal sealed class InlineMainThread : IMainThread
{
    public void Post(Action action) => action();
}
