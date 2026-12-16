namespace Sancho.Providers;

// Id is the permission value saved in agents.json.
internal sealed record PermissionOption(string Id, string Label, string Explanation, IReadOnlyList<string> Arguments);
