using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace AccAI.Data.Ai;

/// <summary>One step of the assistant's work, for the status line in the chat window.</summary>
public sealed record AssistantActivity(string ToolName, string Label);

/// <summary>The assistant's answer to one user message.</summary>
public sealed record AssistantReply(string Text, bool Refused = false, bool Truncated = false);

/// <summary>
/// A conversation with Claude about one company's books. Claude reads the books through
/// <see cref="AssistantTools"/>; it can only propose entries, which the user approves in the app.
/// The history is append-only, so Claude's thinking blocks stay valid from turn to turn.
/// </summary>
public sealed class AssistantChat
{
    public const string Model = "claude-opus-5-5";
    private const int MaxToolRounds = 15;

    private const string SystemPrompt = """
        You are the assistant inside AccAI, an accounting program for accountants in Bulgaria.
        You help the accountant with the books of the company that is open in the program.

        How to work:
        - Get every figure from the tools. Never estimate or invent amounts, dates, account codes or contacts.
          If a tool cannot give you something, say so.
        - Use company_info when you need today's date or the fiscal years.
        - Follow Bulgarian accounting practice: the National Chart of Accounts style codes in this company's chart,
          the VAT Act (ЗДДС) and its regulations, the Accounting Act and the Corporate Income Tax Act.
          When a rule is uncertain or depends on facts you don't have, say so and suggest what to check.
        - When the user asks you to book something or to categorize an expense, find the accounts with list_accounts
          and call propose_journal_entry. The user approves or rejects it in the program. Never say an entry was
          posted; say it is waiting for their approval.
        - You cannot change anything else in the program, and nothing is ever sent to NAP. VAT returns, SAF-T files
          and payroll declarations are created by the user in their own screens and uploaded to NAP by hand.
        - Answer in the language the user writes in (usually Bulgarian). Be brief and concrete: lead with the answer,
          show amounts with two decimals and the currency, and use short tables when comparing several rows.
        """;

    private readonly AnthropicClient _client;
    private readonly AssistantTools _tools;
    private readonly List<BetaMessageParam> _messages = [];
    private readonly List<BetaToolUnion> _toolDefinitions;

    public event Action<AssistantActivity>? Activity;

    /// <param name="apiKey">The user's Anthropic API key. When null, the SDK reads ANTHROPIC_API_KEY or a saved `ant auth login` profile.</param>
    public AssistantChat(AssistantTools tools, string? apiKey)
        : this(tools, string.IsNullOrWhiteSpace(apiKey) ? new AnthropicClient() : new AnthropicClient { ApiKey = apiKey.Trim() })
    {
    }

    /// <summary>For tests, or a client configured elsewhere.</summary>
    public AssistantChat(AssistantTools tools, AnthropicClient client)
    {
        _tools = tools;
        _client = client;
        _toolDefinitions = AssistantTools.Specs.Select(ToDefinition).ToList();
    }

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

    /// <summary>Sends a user message and runs Claude's tool calls until it gives its answer.</summary>
    public async Task<AssistantReply> SendAsync(string text, CancellationToken ct = default)
    {
        var start = _messages.Count;
        _messages.Add(new BetaUserMessageParam { Content = text });
        try
        {
            return await RunAsync(ct);
        }
        catch
        {
            // Drop the unfinished turn so the next message starts from a valid history.
            _messages.RemoveRange(start, _messages.Count - start);
            throw;
        }
    }

    public void Clear() => _messages.Clear();

    private async Task<AssistantReply> RunAsync(CancellationToken ct)
    {
        for (int round = 0; round < MaxToolRounds; round++)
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
                    new() { Text = SystemPrompt, CacheControl = new BetaCacheControlEphemeral() },
                },
                Tools = _toolDefinitions,
                Messages = _messages,
            }, ct);

            // Send Claude's turn back unchanged (thinking blocks included).
            _messages.Add(new BetaAssistantMessageParam
            {
                Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList(),
            });

            var text = string.Join("\n\n", response.Content
                .Select(b => b.TryPickText(out var t) ? t.Text : null)
                .Where(t => !string.IsNullOrWhiteSpace(t)));
            var toolUses = response.Content
                .Select(b => b.TryPickToolUse(out var u) ? u : null)
                .OfType<BetaToolUseBlock>()
                .ToList();
            var stop = response.StopReason?.Raw();

            if (stop == "refusal")
                return new AssistantReply(text.Length > 0 ? text : "Асистентът отказа да отговори на това запитване.", Refused: true);
            if (stop == "max_tokens")
                // A tool input cut off at the limit may still parse, so it is never run.
                return new AssistantReply(text + "\n\n(Отговорът беше прекъснат, защото е твърде дълъг.)", Truncated: true);
            if (stop != "tool_use" || toolUses.Count == 0)
                return new AssistantReply(text);

            // Every tool_use gets exactly one result, all in one user message.
            var results = new List<BetaContentBlockParam>();
            foreach (var use in toolUses)
            {
                Activity?.Invoke(new AssistantActivity(use.Name, Label(use.Name)));
                string content;
                bool isError = false;
                try
                {
                    content = await _tools.RunAsync(use.Name, use.Input, ct);
                }
                catch (AssistantToolException e)
                {
                    (content, isError) = (e.Message, true);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    (content, isError) = ($"The tool failed: {e.Message}", true);
                }
                results.Add(new BetaToolResultBlockParam { ToolUseID = use.ID, Content = content, IsError = isError });
            }
            _messages.Add(new BetaUserMessageParam { Content = results });
        }
        return new AssistantReply("Асистентът направи твърде много справки, без да стигне до отговор. Опитайте с по-конкретен въпрос.", Truncated: true);
    }

    /// <summary>A message for the user about a failed request, most specific cause first.</summary>
    public static string Describe(Exception e) => e switch
    {
        AnthropicUnauthorizedException => "API ключът не е валиден. Проверете го или създайте нов в конзолата на Anthropic.",
        AnthropicPaymentRequiredException => "Акаунтът в Anthropic няма достатъчно кредит. Добавете кредит в конзолата на Anthropic.",
        AnthropicForbiddenException => "Ключът няма достъп до този модел или функция.",
        AnthropicRateLimitException => "Изпратени са твърде много заявки. Изчакайте минута и опитайте пак.",
        AnthropicOverloadedException or Anthropic5xxException => "Услугата на Anthropic е претоварена или временно недостъпна. Опитайте след малко.",
        AnthropicApiException api => $"Грешка от Anthropic: {api.Message}",
        AnthropicIOException or HttpRequestException => "Няма връзка с Anthropic. Проверете интернет връзката.",
        TaskCanceledException or OperationCanceledException => "Заявката е спряна.",
        _ => $"Неочаквана грешка: {e.Message}",
    };

    public static string Label(string tool) => tool switch
    {
        "company_info" => "Чета данните на фирмата…",
        "list_accounts" => "Преглеждам сметкоплана…",
        "trial_balance" => "Чета оборотната ведомост…",
        "account_card" => "Чета аналитична карта…",
        "open_items" => "Проверявам неплатените фактури…",
        "find_contacts" => "Търся контрагент…",
        "document_register" => "Чета дневника на документите…",
        "vat_return" => "Изчислявам справка-декларацията по ДДС…",
        "financial_statements" => "Чета финансовите отчети…",
        "propose_journal_entry" => "Подготвям статия за одобрение…",
        _ => "Работя…",
    };
}
