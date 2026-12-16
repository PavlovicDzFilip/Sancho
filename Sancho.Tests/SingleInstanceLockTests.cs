namespace Sancho.Tests;

public class SingleInstanceLockTests
{
    [Fact]
    public void TryAcquire_SameNameWhileHeld_IsRefused()
    {
        var name = $"Sancho.Tests.{Guid.NewGuid():N}";

        using var first = SingleInstanceLock.TryAcquire(name);
        Assert.NotNull(first);

        Assert.Null(SingleInstanceLock.TryAcquire(name));
    }

    [Fact]
    public void TryAcquire_AfterRelease_Succeeds()
    {
        var name = $"Sancho.Tests.{Guid.NewGuid():N}";

        var first = SingleInstanceLock.TryAcquire(name);
        Assert.NotNull(first);
        first.Dispose();

        using var second = SingleInstanceLock.TryAcquire(name);
        Assert.NotNull(second);
    }
}
