using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AccAI.Data.Ai;

/// <summary>
/// Settings for Cloudflare Workers AI (configuration section "CloudflareAI"). The account id and API token are
/// server secrets: set them as environment variables (CloudflareAI__AccountId, CloudflareAI__ApiToken) or in a
/// secret manager, never in appsettings.json in the repository. They are only used on the server.
/// </summary>
public sealed class CloudflareAiOptions
{
    public const string SectionName = "CloudflareAI";
    public const string DefaultModel = "@cf/zai-org/glm-4.7-flash";

    public bool Enabled { get; set; } = true;
    public string? AccountId { get; set; }
    public string? ApiToken { get; set; }
    public string? Model { get; set; } = DefaultModel;
    public string BaseUrl { get; set; } = "https://api.cloudflare.com/client/v4";

    /// <summary>How long one call may take, retries not included.</summary>
    public int TimeoutSeconds { get; set; } = 90;

    /// <summary>Retries after a 429 (rate limit, not the daily quota), a 5xx or a dropped connection.</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>Upper limit for one answer, reasoning included.</summary>
    public int MaxOutputTokens { get; set; } = 8192;

    /// <summary>Calls to Cloudflare per minute from the whole server. 0 turns the limit off.</summary>
    public int RequestsPerMinute { get; set; } = 30;

    /// <summary>On, with both an account id and a token.</summary>
    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(AccountId) && !string.IsNullOrWhiteSpace(ApiToken);

    public string ModelOrDefault => string.IsNullOrWhiteSpace(Model) ? DefaultModel : Model.Trim();

    public Uri Endpoint => new($"{BaseUrl.TrimEnd('/')}/accounts/{Uri.EscapeDataString(AccountId?.Trim() ?? "")}/ai/v1/chat/completions");

    /// <summary>Never prints the token.</summary>
    public override string ToString() => $"CloudflareAI(Enabled={Enabled}, Model={ModelOrDefault}, Configured={IsConfigured})";
}

/// <summary>
/// Limits calls per minute across the whole server, so many users at once don't burn the shared Cloudflare quota
/// or hit Cloudflare's own rate limit. A call waits for a free slot up to a limit, then fails with a clear message.
/// </summary>
public sealed class AssistantRateLimiter(int perMinute)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly Queue<DateTime> _recent = new();

    public int PerMinute { get; } = perMinute;

    public async Task WaitAsync(TimeSpan maxWait, CancellationToken ct)
    {
        if (PerMinute <= 0) return;
        var waited = TimeSpan.Zero;
        while (true)
        {
            TimeSpan delay;
            lock (_recent)
            {
                var now = DateTime.UtcNow;
                while (_recent.Count > 0 && now - _recent.Peek() >= Window) _recent.Dequeue();
                if (_recent.Count < PerMinute)
                {
                    _recent.Enqueue(now);
                    return;
                }
                delay = _recent.Peek() + Window - now + TimeSpan.FromMilliseconds(20);
            }
            if (waited + delay > maxWait)
                throw new AssistantProviderException("Асистентът получава твърде много заявки в момента. Изчакайте минута и опитайте пак.", 429);
            await Task.Delay(delay, ct);
            waited += delay;
        }
    }
}

/// <summary>
/// Cloudflare Workers AI through its OpenAI-compatible Chat Completions API
/// (POST /accounts/{account_id}/ai/v1/chat/completions, Authorization: Bearer token).
/// The default model is GLM-4.7-Flash, which supports function calling.
/// </summary>
public sealed partial class CloudflareWorkersAiProvider : IAssistantProvider
{
    private static readonly JsonSerializerOptions JsonOut = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpClient _http;
    private readonly CloudflareAiOptions _options;
    private readonly AssistantRateLimiter? _limiter;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <param name="http">A client with no base address; the provider sets the URL and token on each request.</param>
    /// <param name="limiter">Shared by every chat on the server. Null for no limit.</param>
    /// <param name="delay">For tests: waits between retries.</param>
    public CloudflareWorkersAiProvider(HttpClient http, CloudflareAiOptions options, AssistantRateLimiter? limiter = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (!options.IsConfigured)
            throw new InvalidOperationException("Cloudflare Workers AI is not configured: set CloudflareAI:AccountId and CloudflareAI:ApiToken.");
        _http = http;
        _options = options;
        _limiter = limiter;
        _delay = delay ?? Task.Delay;
    }

    public string DisplayName => "Cloudflare Workers AI";
    public string Model => _options.ModelOrDefault;

    public async Task<AssistantCompletion> CompleteAsync(AssistantRequest request, CancellationToken ct)
    {
        var body = BuildRequestBody(request, Model, _options.MaxOutputTokens).ToJsonString(JsonOut);
        if (_limiter != null) await _limiter.WaitAsync(TimeSpan.FromSeconds(30), ct);

        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan? retryAfter;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _options.TimeoutSeconds)));
                using var message = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiToken!.Trim());
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var response = await SendAsync(message, timeout.Token, ct);
                var text = await response.Content.ReadAsStringAsync(timeout.Token);
                if (response.IsSuccessStatusCode)
                    return ParseResponse(text);

                var status = (int)response.StatusCode;
                var error = ErrorMessage(text);
                var retryable = status is (429 or 500 or 502 or 503 or 504) && !IsDailyQuota(error);
                if (!retryable || attempt >= _options.MaxRetries)
                    throw new AssistantProviderException(DescribeStatus(status, error), status) { IsQuotaExhausted = status == 429 && IsDailyQuota(error) };
                retryAfter = response.Headers.RetryAfter?.Delta;
            }
            catch (HttpRequestException) when (attempt < _options.MaxRetries && !ct.IsCancellationRequested)
            {
                retryAfter = null;
            }
            var wait = retryAfter ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
            await _delay(wait > TimeSpan.FromSeconds(20) ? TimeSpan.FromSeconds(20) : wait, ct);
        }
    }

    /// <summary>Sends the request, turning our own timeout into a clear error while a user's stop stays a cancellation.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken timeout, CancellationToken user)
    {
        try
        {
            return await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout);
        }
        catch (OperationCanceledException e) when (!user.IsCancellationRequested)
        {
            throw new AssistantProviderException(
                $"Cloudflare Workers AI не отговори за {_options.TimeoutSeconds} секунди. Опитайте пак или задайте по-кратък въпрос.", 408, e);
        }
    }

    /// <summary>The OpenAI-style request: system prompt, the whole conversation and the tool definitions.</summary>
    public static JsonObject BuildRequestBody(AssistantRequest request, string model, int maxOutputTokens)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt } };
        foreach (var m in request.Messages)
        {
            switch (m)
            {
                case AssistantUserMessage u:
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = u.Text });
                    break;
                case AssistantModelMessage a:
                    var msg = new JsonObject { ["role"] = "assistant", ["content"] = a.Text };
                    if (a.ToolCalls.Count > 0)
                    {
                        msg["tool_calls"] = new JsonArray(a.ToolCalls.Select(c => (JsonNode)new JsonObject
                        {
                            ["id"] = c.Id,
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = c.Name,
                                ["arguments"] = JsonSerializer.Serialize(c.Input, JsonOut),
                            },
                        }).ToArray());
                    }
                    messages.Add(msg);
                    break;
                case AssistantToolResultsMessage r:
                    foreach (var x in r.Results)
                        messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = x.ToolCallId, ["content"] = x.IsError ? "ERROR: " + x.Content : x.Content });
                    break;
            }
        }

        var tools = new JsonArray(request.Tools.Select(t => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = JsonSerializer.SerializeToNode(t.Properties, JsonOut),
                    ["required"] = new JsonArray(t.Required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
                },
            },
        }).ToArray());

        var body = new JsonObject { ["model"] = model, ["messages"] = messages };
        if (request.Tools.Count > 0)
        {
            body["tools"] = tools;
            body["tool_choice"] = "auto";
        }
        body["max_completion_tokens"] = maxOutputTokens;
        return body;
    }

    /// <summary>Reads choices[0] of a Chat Completions response (also when Cloudflare wraps it in "result").</summary>
    public static AssistantCompletion ParseResponse(string json)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement; }
        catch (JsonException e) { throw new AssistantProviderException("Cloudflare Workers AI върна отговор, който не може да се прочете.", null, e); }
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object)
            root = wrapped;
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new AssistantProviderException("Cloudflare Workers AI върна празен отговор. Опитайте пак.");

        var choice = choices[0];
        var message = choice.TryGetProperty("message", out var m) ? m : default;
        var text = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var c) ? ContentText(c) : "";
        text = ThinkBlock().Replace(text, "").Trim();

        var calls = new List<AssistantToolCall>();
        if (message.ValueKind == JsonValueKind.Object && message.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in tc.EnumerateArray())
            {
                var fn = call.TryGetProperty("function", out var f) ? f : call;
                var name = fn.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var id = call.TryGetProperty("id", out var i) && i.GetString() is { Length: > 0 } s ? s : "call_" + Guid.NewGuid().ToString("N")[..24];
                var (input, error) = ParseArguments(fn.TryGetProperty("arguments", out var a) ? a : default);
                calls.Add(new AssistantToolCall(id, name, input, error));
            }
        }

        var finish = choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String ? fr.GetString() : null;
        var stop = finish switch
        {
            "length" => AssistantStop.MaxTokens,
            "content_filter" => AssistantStop.Refusal,
            _ when calls.Count > 0 => AssistantStop.ToolUse,
            _ => AssistantStop.EndTurn,
        };
        return new AssistantCompletion(text, calls, stop) { Usage = ParseUsage(root) };
    }

    private static AssistantTokenUsage? ParseUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) return null;
        static long Read(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
        return new AssistantTokenUsage(Read(u, "prompt_tokens"), Read(u, "completion_tokens"));
    }

    private static string ContentText(JsonElement content) => content.ValueKind switch
    {
        JsonValueKind.String => content.GetString() ?? "",
        JsonValueKind.Array => string.Concat(content.EnumerateArray()
            .Select(p => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("text", out var t) ? t.GetString() : p.ValueKind == JsonValueKind.String ? p.GetString() : null)),
        _ => "",
    };

    /// <summary>Tool arguments come as a JSON string by the OpenAI format, but some models send an object.</summary>
    private static (IReadOnlyDictionary<string, JsonElement> Input, string? Error) ParseArguments(JsonElement args)
    {
        var empty = new Dictionary<string, JsonElement>();
        try
        {
            var obj = args.ValueKind switch
            {
                JsonValueKind.Object => args,
                JsonValueKind.String when string.IsNullOrWhiteSpace(args.GetString()) => default,
                JsonValueKind.String => JsonDocument.Parse(args.GetString()!).RootElement,
                _ => default,
            };
            if (obj.ValueKind == JsonValueKind.Undefined) return (empty, null);
            if (obj.ValueKind != JsonValueKind.Object)
                return (empty, "The tool arguments must be a JSON object. Call the tool again with valid arguments.");
            return (obj.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()), null);
        }
        catch (JsonException)
        {
            return (empty, "The tool arguments were not valid JSON. Call the tool again with a valid JSON object.");
        }
    }

    /// <summary>The service's own explanation from either error format: Cloudflare's "errors" list or OpenAI's "error".</summary>
    public static string ErrorMessage(string body)
    {
        try
        {
            var root = JsonDocument.Parse(body).RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
                    return string.Join("; ", errors.EnumerateArray().Select(e =>
                        (e.TryGetProperty("code", out var code) ? code + ": " : "") + (e.TryGetProperty("message", out var msg) ? msg.GetString() : e.ToString())));
                if (root.TryGetProperty("error", out var error))
                    return error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var em) ? em.GetString() ?? "" : error.ToString();
            }
        }
        catch (JsonException) { }
        var trimmed = body.Trim();
        return trimmed.Length == 0 ? "няма описание" : trimmed.Length > 300 ? trimmed[..300] + "…" : trimmed;
    }

    private static bool IsDailyQuota(string error) =>
        error.Contains("neurons", StringComparison.OrdinalIgnoreCase) || error.Contains("daily", StringComparison.OrdinalIgnoreCase)
        || error.Contains("4006", StringComparison.Ordinal);

    private string DescribeStatus(int status, string error) => status switch
    {
        _ when error.Contains("7003", StringComparison.Ordinal) || error.Contains("object identifier", StringComparison.OrdinalIgnoreCase) =>
            "Cloudflare не намира акаунта. Администраторът на сървъра трябва да провери CloudflareAI:AccountId.",
        429 when IsDailyQuota(error) =>
            "Безплатната дневна квота на Cloudflare Workers AI (10 000 Neurons) е изчерпана. Асистентът ще работи отново след 00:00 UTC.",
        429 => "Cloudflare Workers AI ограничи броя заявки. Изчакайте минута и опитайте пак.",
        400 => $"Cloudflare Workers AI отхвърли заявката (грешка 400): {error}",
        401 or 403 => "Cloudflare отказа достъп до Workers AI. Администраторът на сървъра трябва да провери CloudflareAI:AccountId и " +
                      "CloudflareAI:ApiToken (токенът трябва да има права Workers AI - Read и Workers AI - Edit).",
        404 => $"Моделът {Model} или акаунтът в Cloudflare не е намерен: {error}",
        408 => "Cloudflare Workers AI не отговори навреме. Опитайте пак.",
        413 => "Разговорът стана твърде дълъг за модела. Започнете нов разговор.",
        >= 500 => "Cloudflare Workers AI е временно недостъпен. Опитайте след малко.",
        _ => $"Грешка от Cloudflare Workers AI ({status}): {error}",
    };

    public string Describe(Exception e) => e switch
    {
        AssistantProviderException p => p.Message,
        HttpRequestException => "Няма връзка с Cloudflare Workers AI. Проверете интернет връзката на сървъра.",
        TaskCanceledException or OperationCanceledException => "Заявката е спряна.",
        _ => $"Неочаквана грешка: {e.Message}",
    };

    [GeneratedRegex(@"^\s*<think>.*?</think>", RegexOptions.Singleline)]
    private static partial Regex ThinkBlock();
}
