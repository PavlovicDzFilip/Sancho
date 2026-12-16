using Sancho.Providers;

namespace Sancho.Tests;

internal sealed class FakeProvider(string id = "fake", string name = "Fake Provider") : IProvider
{
    private static readonly IReadOnlyList<PermissionOption> Options =
    [
        new("default", "Default", "Does what it's allowed to.", []),
        new("everything", "Everything", "Does everything.", ["--everything"]),
    ];

    public bool Installed { get; set; } = true;

    public string Id => id;

    public string Name => name;

    public IReadOnlyList<PermissionOption> PermissionOptions => Options;

    public bool IsInstalled() => Installed;
}
