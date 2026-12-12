using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

public sealed class AgentCreationDialogTests
{
    [Fact]
    public void CreationChoicesAreExactlyTheHandledSet()
        => ClosedUnionAssertions.AssertCases<AgentCreationChoice>("BackendChoice");

    [Fact]
    public void DefaultsToRunBackendAndCompletesWithSelectedBackendAndDirectory()
    {
        using var root = new TempDir();
        var target = root.CreateDirectory("project");
        var dialog = new AgentCreationDialog(
            ["claude", "codex"], "codex", root.Path, getDirectories: _ => [target]);

        Assert.Equal(1, dialog.SelectedIndex);
        dialog.Confirm();
        Assert.Equal(AgentCreationStage.Permission, dialog.Stage);
        dialog.Confirm();
        Assert.Equal(AgentCreationStage.Directory, dialog.Stage);
        dialog.MoveSelection(1);
        Assert.Equal("project", dialog.DirectoryRows[1].Label);
        dialog.Confirm();

        var choice = Assert.IsType<AgentCreationChoice.BackendChoice>(dialog.Choice);
        Assert.Equal("codex", choice.Backend);
        Assert.Equal(target, choice.Directory);
        Assert.Equal("default", choice.PermissionMode);
        Assert.Empty(choice.AdditionalArguments);
        Assert.False(choice.MeetingMode);
        Assert.False(dialog.IsCancelled);
    }

    [Fact]
    public void CanChooseAnotherBackendAndNavigateBackToParentDirectory()
    {
        using var root = new TempDir();
        var child = root.CreateDirectory("child");
        var dialog = new AgentCreationDialog(["claude", "codex"], "codex", child);

        dialog.MoveSelection(-1);
        Assert.Equal("claude", dialog.SelectedBackend);
        dialog.Confirm();
        Assert.Equal(AgentCreationStage.Permission, dialog.Stage);
        dialog.Confirm();
        Assert.All(dialog.DirectoryRows, row => Assert.NotEqual(AgentCreationDirectoryRowKind.Parent, row.Kind));
        dialog.NavigateBack();

        Assert.Equal(root.Path, dialog.CurrentDirectory);
        dialog.Confirm();
        var choice = Assert.IsType<AgentCreationChoice.BackendChoice>(dialog.Choice);
        Assert.Equal("claude", choice.Backend);
        Assert.Equal(root.Path, choice.Directory);
        Assert.Equal("default", choice.PermissionMode);
        Assert.Empty(choice.AdditionalArguments);
        Assert.False(choice.MeetingMode);
    }


    [Fact]
    public void AnotherAgentCanUseTheSelectedDirectory()
    {
        using var root = new TempDir();
        var child = root.CreateDirectory("shared");
        var dialog = new AgentCreationDialog(
            ["codex"], "codex", root.Path, getDirectories: _ => [child]);

        dialog.Confirm();
        dialog.Confirm();
        dialog.MoveSelection(1);
        dialog.Confirm();

        Assert.Equal(child, dialog.Choice?.Directory);
    }

    [Fact]
    public void RightNavigatesIntoSelectedChildAndLeftReturnsToParent()
    {
        using var root = new TempDir();
        var child = root.CreateDirectory("child");
        var dialog = new AgentCreationDialog(["codex"], "codex", root.Path, getDirectories: _ => [child]);
        dialog.Confirm();
        Assert.Equal(AgentCreationStage.Permission, dialog.Stage);
        dialog.Confirm();

        dialog.MoveSelection(1);
        dialog.NavigateForward();
        Assert.Equal(child, dialog.CurrentDirectory);
        dialog.NavigateBack();
        Assert.Equal(root.Path, dialog.CurrentDirectory);
    }

    [Fact]
    public void AvailableChildCanBeConfirmedDirectly()
    {
        using var root = new TempDir();
        var child = root.CreateDirectory("child");
        var dialog = new AgentCreationDialog(["codex"], "codex", root.Path, getDirectories: _ => [child]);
        dialog.Confirm();
        Assert.Equal(AgentCreationStage.Permission, dialog.Stage);
        dialog.Confirm();
        dialog.MoveSelection(1);
        dialog.Confirm();

        var choice = Assert.IsType<AgentCreationChoice.BackendChoice>(dialog.Choice);
        Assert.Equal("codex", choice.Backend);
        Assert.Equal(child, choice.Directory);
        Assert.Equal("default", choice.PermissionMode);
        Assert.Empty(choice.AdditionalArguments);
        Assert.False(choice.MeetingMode);
    }

    [Fact]
    public void DirectoryComparisonUsesPlatformPathRules()
    {
        using var root = new TempDir();
        var otherCase = root.Path.ToUpperInvariant();

        Assert.Equal(OperatingSystem.IsWindows(), AgentCreationDialog.DirectoriesEqual(root.Path, otherCase));
    }

    [Fact]
    public void EscapeCancelsAtEitherStageWithoutProducingAChoice()
    {
        using var root = new TempDir();
        var backendDialog = new AgentCreationDialog(["codex"], "codex", root.Path);
        backendDialog.Cancel();
        Assert.True(backendDialog.IsCancelled);
        Assert.Null(backendDialog.Choice);

        var directoryDialog = new AgentCreationDialog(["codex"], "codex", root.Path);
        directoryDialog.Confirm();
        directoryDialog.Cancel();
        Assert.True(directoryDialog.IsCancelled);
        Assert.Null(directoryDialog.Choice);
    }

    [Fact]
    public void UnreadableDirectoryShowsInlineErrorAndNoBackendsShowsInstallHint()
    {
        using var root = new TempDir();
        var inaccessible = new AgentCreationDialog(
            ["codex"], "codex", root.Path, getDirectories: _ => throw new UnauthorizedAccessException());
        Assert.Contains("Could not list", inaccessible.Error);

        var noBackends = new AgentCreationDialog([], null, root.Path);
        noBackends.Confirm();
        Assert.Contains("Install a supported", noBackends.Error);
    }

    private sealed class TempDir : IDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "sancho-picker-" + Guid.NewGuid().ToString("N"));

        internal TempDir() => Directory.CreateDirectory(Path);

        internal string CreateDirectory(string name)
        {
            var path = System.IO.Path.Combine(Path, name);
            Directory.CreateDirectory(path);
            return path;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
