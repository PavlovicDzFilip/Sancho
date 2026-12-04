using System.Reflection;
using Sancho.Console.Orchestration;

namespace Sancho.Tests;

/// <summary>
/// The one private-field seam the tests share: inject a notes writer where
/// production opens the daily notes file, so the field name lives in one place.
/// </summary>
internal static class OrchestratorTestSeams
{
    internal static void SetNotes(Orchestrator orchestrator, StreamWriter writer)
        => typeof(Orchestrator)
            .GetField("_notes", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(orchestrator, writer);
}
