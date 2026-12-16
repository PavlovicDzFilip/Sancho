namespace Sancho;

internal interface IMainThread
{
    void Post(Action action);
}
