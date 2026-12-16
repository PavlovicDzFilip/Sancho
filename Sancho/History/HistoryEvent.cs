using System.Text.Json.Serialization;

namespace Sancho.History;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TurnStarted), "turnStarted")]
[JsonDerivedType(typeof(AgentAnswered), "agentAnswered")]
[JsonDerivedType(typeof(ToolCallStarted), "toolCallStarted")]
[JsonDerivedType(typeof(ToolCallFinished), "toolCallFinished")]
[JsonDerivedType(typeof(TurnEnded), "turnEnded")]
[JsonDerivedType(typeof(ShellCommandRan), "shellCommandRan")]
[JsonDerivedType(typeof(ConversationStarted), "conversationStarted")]
internal abstract record HistoryEvent(DateTimeOffset Timestamp);

internal sealed record TurnStarted(DateTimeOffset Timestamp, IReadOnlyList<Message> Messages) : HistoryEvent(Timestamp);

internal sealed record AgentAnswered(DateTimeOffset Timestamp, string Text) : HistoryEvent(Timestamp);

internal sealed record ToolCallStarted(DateTimeOffset Timestamp, string Id, string Tool, string Summary) : HistoryEvent(Timestamp);

internal sealed record ToolCallFinished(DateTimeOffset Timestamp, string Id, bool Succeeded) : HistoryEvent(Timestamp);

internal sealed record TurnEnded(DateTimeOffset Timestamp, TurnOutcome Outcome, string? Error) : HistoryEvent(Timestamp);

// ExitCode is null when the Shell command was stopped before it exited.
internal sealed record ShellCommandRan(DateTimeOffset Timestamp, string Command, string Output, int? ExitCode, int LinesCut) : HistoryEvent(Timestamp);

internal sealed record ConversationStarted(DateTimeOffset Timestamp, string ConversationId) : HistoryEvent(Timestamp);

// Shown in History but never saved: it isn't a JsonDerivedType, so HistoryFile can't write it.
internal sealed record Notice(DateTimeOffset Timestamp, string Text, bool IsError) : HistoryEvent(Timestamp);
