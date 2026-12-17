using Sancho.Providers;

namespace Sancho.Tests;

internal sealed class FakeProvider(string id = "fake", string name = "Fake Provider") : IProvider
{
    private static readonly IReadOnlyList<PermissionOption> Options =
    [
        new("default", "Default", "Does what it's allowed to.", []),
        new("everything", "Everything", "Does everything.", ["--everything"]),
    ];

    // Open can run on a thread-pool thread, when a Turn ends and the next one starts, so every member it shares with the test is guarded.
    private readonly object _gate = new();
    private readonly List<string?> _openedWith = [];
    private readonly List<FakeConversation> _conversations = [];
    private Exception? _openFailure;

    public bool Installed { get; set; } = true;

    public Exception? OpenFailure
    {
        get
        {
            lock (_gate)
            {
                return _openFailure;
            }
        }
        set
        {
            lock (_gate)
            {
                _openFailure = value;
            }
        }
    }

    public IReadOnlyList<string?> OpenedWith
    {
        get
        {
            lock (_gate)
            {
                return [.. _openedWith];
            }
        }
    }

    public IReadOnlyList<FakeConversation> Conversations
    {
        get
        {
            lock (_gate)
            {
                return [.. _conversations];
            }
        }
    }

    public string Id => id;

    public string Name => name;

    public IReadOnlyList<PermissionOption> PermissionOptions => Options;

    public bool IsInstalled() => Installed;

    public IConversation Open(string directory, PermissionOption permission, string? conversationId)
    {
        lock (_gate)
        {
            _openedWith.Add(conversationId);
            if (_openFailure is { } failure)
            {
                throw failure;
            }

            var conversation = new FakeConversation(conversationId ?? $"conversation-{_openedWith.Count}");
            _conversations.Add(conversation);
            return conversation;
        }
    }
}
