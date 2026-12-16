namespace Sancho.Providers;

internal interface IProvider
{
    // The provider value saved in agents.json, such as "claude".
    string Id { get; }

    string Name { get; }

    IReadOnlyList<PermissionOption> PermissionOptions { get; }

    bool IsInstalled();
}
