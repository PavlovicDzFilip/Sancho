namespace Sancho.Tests;

internal sealed class TestScreen
{
    internal (int Width, int Height) Size { get; set; } = (80, 24);
    internal (int Width, int Height) Measure() => Size;
}
