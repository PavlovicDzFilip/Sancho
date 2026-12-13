using System.Reflection;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Pins a closed union's complete set of nested cases. A new case must be
/// handled in the type's switch; this fails a test first, so the
/// <c>UnreachableException</c> arm cannot silently absorb it.
/// </summary>
internal static class ClosedUnionAssertions
{
    internal static void AssertCases<T>(params string[] expectedNames)
    {
        var cases = typeof(T)
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .Where(type => type.IsSubclassOf(typeof(T)))
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expectedNames.OrderBy(name => name, StringComparer.Ordinal).ToArray(), cases);
    }
}
