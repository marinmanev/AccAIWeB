using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace AccAI.Data.Ai;

/// <summary>
/// Optional: Anthropic Claude, for offices that enter their own Anthropic API key (or a server that sets one).
/// The app works without it; <see cref="CloudflareWorkersAiProvider"/> is the default.
/// </summary>
public sealed class AnthropicAssistantProvider : IAssistantProvider
{
    public const string DefaultModel = "claude-opus-5-5";

    private readonly AnthropicClient _client;

    /// <param name="apiKey">The Anthropic API key. When null, the SDK reads ANTHROPIC_API_KEY or a saved `ant auth login` profile.</param>
    public AnthropicAssistantProvider(string? apiKey)
        : this(string.IsNullOrWhiteSpace(apiKey) ? new AnthropicClient() : new AnthropicClient { ApiKey = apiKey.Trim() })
    {
    }

    /// <summary>For tests, or a client configured elsewhere.</summary>
    public AnthropicAssistantProvider(AnthropicClient client) => _client = client;

    public string DisplayName => "Anthropic Claude";
    public string Model => DefaultModel;

    public static BetaToolUnion ToDefinition(AssistantToolSpec spec) => new BetaTool
    {
        Name = spec.Name,
        Description = spec.Description,
        InputSchema = new InputSchema
        {
            Properties = spec.Properties.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value)),
            Required = spec.Required,
        },
    };

    public async Task<AssistantCompletion> CompleteAsync(AssistantRequest request, CancellationToken ct)
    {
        var response = await _client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 16000,
            OutputConfig = new BetaOutputConfig { Effort = Effort.High },
            // A refusal in a category with a recommended fallback model is answered by that model in the same call.
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            System = new List<BetaTextBlockParam>
            {
                new() { Text = request.SystemPrompt, CacheControl = new BetaCacheControlEphemeral() },
            },
            Tools = request.Tools.Select(ToDefinition).ToList(),
            Messages = request.Messages.Select(ToParam).ToList(),
        }, ct);

        var text = string.Join("\n\n", response.Content
            .Select(b => b.TryPickText(out var t) ? t.Text : null)
            .Where(t => !string.IsNullOrWhiteSpace(t)));
        var calls = response.Content
            .Select(b => b.TryPickToolUse(out var u) ? u : null)
            .OfType<BetaToolUseBlock>()
            .Select(u => new AssistantToolCall(u.ID, u.Name, u.Input))
            .ToList();
        var stop = response.StopReason?.Raw() switch
        {
            "refusal" => AssistantStop.Refusal,
            "max_tokens" => AssistantStop.MaxTokens,
            "tool_use" when calls.Count > 0 => AssistantStop.ToolUse,
            _ => AssistantStop.EndTurn,
        };
        // Claude's turn goes back unchanged (thinking blocks included), so keep the raw blocks.
        var raw = response.Content.Select(b => b.Json).ToList();
        return new AssistantCompletion(text, stop == AssistantStop.EndTurn ? [] : calls, stop, raw)
        {
            Usage = new AssistantTokenUsage(response.Usage.InputTokens, response.Usage.OutputTokens),
        };
    }

    private static BetaMessageParam ToParam(AssistantMessage m) => m switch
    {
        AssistantUserMessage u => new BetaUserMessageParam { Content = u.Text },
        AssistantModelMessage { ProviderState: List<JsonElement> raw } => new BetaAssistantMessageParam
        {
            Content = raw.Select(j => new BetaContentBlockParam(j)).ToList(),
        },
        AssistantModelMessage a => new BetaAssistantMessageParam
        {
            Content = a.ToolCalls.Count == 0
                ? a.Text
                : (a.Text.Length > 0 ? [new BetaTextBlockParam { Text = a.Text }] : new List<BetaContentBlockParam>())
                    .Concat(a.ToolCalls.Select(c => (BetaContentBlockParam)new BetaToolUseBlockParam
                    {
                        ID = c.Id, Name = c.Name, Input = c.Input.ToDictionary(p => p.Key, p => p.Value),
                    })).ToList(),
        },
        AssistantToolResultsMessage r => new BetaUserMessageParam
        {
            Content = r.Results.Select(x => (BetaContentBlockParam)new BetaToolResultBlockParam
            {
                ToolUseID = x.ToolCallId, Content = x.Content, IsError = x.IsError,
            }).ToList(),
        },
        _ => throw new ArgumentException($"Unknown message type {m.GetType().Name}."),
    };

    /// <summary>A message for the user about a failed request, most specific cause first.</summary>
    public string Describe(Exception e) => e switch
    {
        AssistantProviderException p => p.Message,
        AnthropicBadRequestException bad when Reason(bad).Contains("credit balance", StringComparison.OrdinalIgnoreCase) =>
            "Акаунтът в Anthropic няма достатъчно кредит. Добавете кредит в конзолата на Anthropic (Settings → Billing) и опитайте пак." + Details(bad),
        AnthropicBadRequestException bad => $"Anthropic отхвърли заявката (грешка 400): {Reason(bad)}" + Details(bad),
        AnthropicUnauthorizedException => "API ключът не е валиден. Проверете го или създайте нов в конзолата на Anthropic.",
        AnthropicPaymentRequiredException => "Акаунтът в Anthropic няма достатъчно кредит. Добавете кредит в конзолата на Anthropic.",
        AnthropicForbiddenException => "Ключът няма достъп до този модел или функция.",
        AnthropicNotFoundException nf => $"Моделът {Model} не е достъпен с този ключ: {Reason(nf)}" + Details(nf),
        AnthropicRateLimitException => "Изпратени са твърде много заявки. Изчакайте минута и опитайте пак.",
        AnthropicOverloadedException or Anthropic5xxException => "Услугата на Anthropic е претоварена или временно недостъпна. Опитайте след малко.",
        AnthropicApiException api => $"Грешка от Anthropic ({(int)api.StatusCode}): {Reason(api)}" + Details(api),
        AnthropicIOException or HttpRequestException => "Няма връзка с Anthropic. Проверете интернет връзката.",
        TaskCanceledException or OperationCanceledException => "Заявката е спряна.",
        _ => $"Неочаквана грешка: {e.Message}",
    };

    /// <summary>Anthropic's own explanation (error.message), or the raw body when it sent no JSON.</summary>
    private static string Reason(AnthropicApiException e) =>
        !string.IsNullOrWhiteSpace(e.ApiMessage) ? e.ApiMessage!
        : !string.IsNullOrWhiteSpace(e.ResponseBody) ? e.ResponseBody.Trim()
        : "няма описание";

    /// <summary>The error type and request id, so the cause can be looked up in the Anthropic Console.</summary>
    private static string Details(AnthropicApiException e)
    {
        var parts = new List<string>();
        if (e.Type?.Raw() is { Length: > 0 } type) parts.Add(type);
        if (!string.IsNullOrWhiteSpace(e.RequestID)) parts.Add("request_id: " + e.RequestID);
        return parts.Count == 0 ? "" : $" ({string.Join(", ", parts)})";
    }
}
