using System.Text.Json;

namespace AccAI.Data.Ai;

/// <summary>
/// A language model service the assistant can talk to. <see cref="AssistantChat"/> owns the conversation,
/// the tool loop and the accounting tools; a provider only turns one request into one model response.
/// </summary>
public interface IAssistantProvider
{
    /// <summary>Shown to the user, e.g. "Cloudflare Workers AI".</summary>
    string DisplayName { get; }

    /// <summary>The model id sent to the service.</summary>
    string Model { get; }

    /// <summary>Asks the model for its next turn: an answer, tool calls, or both.</summary>
    Task<AssistantCompletion> CompleteAsync(AssistantRequest request, CancellationToken ct);

    /// <summary>A message for the user about a failed request, in Bulgarian.</summary>
    string Describe(Exception e);
}

/// <summary>Everything a provider needs for one call.</summary>
public sealed record AssistantRequest(string SystemPrompt, IReadOnlyList<AssistantToolSpec> Tools, IReadOnlyList<AssistantMessage> Messages);

/// <summary>One message of the conversation, in a form that does not depend on the provider.</summary>
public abstract record AssistantMessage;

public sealed record AssistantUserMessage(string Text) : AssistantMessage;

/// <param name="ProviderState">
/// What the provider needs to send this turn back exactly as it came (Anthropic's content blocks with thinking
/// signatures). Null for providers that rebuild the turn from <paramref name="Text"/> and <paramref name="ToolCalls"/>.
/// </param>
public sealed record AssistantModelMessage(string Text, IReadOnlyList<AssistantToolCall> ToolCalls, object? ProviderState = null) : AssistantMessage;

/// <summary>The results of every tool call of the previous model turn, in the same order.</summary>
public sealed record AssistantToolResultsMessage(IReadOnlyList<AssistantToolResult> Results) : AssistantMessage;

/// <param name="Input">The parsed arguments. Empty when they could not be parsed; see <paramref name="InputError"/>.</param>
/// <param name="InputError">Why the arguments could not be read. The call is then answered with this error instead of being run.</param>
public sealed record AssistantToolCall(string Id, string Name, IReadOnlyDictionary<string, JsonElement> Input, string? InputError = null);

public sealed record AssistantToolResult(string ToolCallId, string ToolName, string Content, bool IsError);

public enum AssistantStop
{
    /// <summary>The model finished its answer.</summary>
    EndTurn,
    /// <summary>The model wants tool results before it continues.</summary>
    ToolUse,
    /// <summary>The answer hit the output limit.</summary>
    MaxTokens,
    /// <summary>The model refused, or the provider's content filter stopped it.</summary>
    Refusal,
}

public sealed record AssistantCompletion(string Text, IReadOnlyList<AssistantToolCall> ToolCalls, AssistantStop Stop, object? ProviderState = null)
{
    /// <summary>Tokens the call used, when the service reports them.</summary>
    public AssistantTokenUsage? Usage { get; init; }
}

/// <summary>A failed request whose message is already written for the user.</summary>
public sealed class AssistantProviderException(string userMessage, int? statusCode = null, Exception? inner = null)
    : Exception(userMessage, inner)
{
    public int? StatusCode { get; } = statusCode;

    /// <summary>The daily quota (the service's or the app's own) is used up; calls stop until the next day.</summary>
    public bool IsQuotaExhausted { get; init; }
}
