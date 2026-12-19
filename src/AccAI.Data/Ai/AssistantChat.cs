using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AccAI.Data.Ai.Knowledge;

namespace AccAI.Data.Ai;

/// <summary>One step of the assistant's work, for the status line in the chat window.</summary>
public sealed record AssistantActivity(string ToolName, string Label);

/// <summary>Tokens one model call used, as the service reported them.</summary>
public sealed record AssistantTokenUsage(long InputTokens, long OutputTokens)
{
    public static readonly AssistantTokenUsage Zero = new(0, 0);
    public AssistantTokenUsage Add(AssistantTokenUsage? other) => other is null ? this : new(InputTokens + other.InputTokens, OutputTokens + other.OutputTokens);
}

/// <summary>The assistant's answer to one user message.</summary>
public sealed record AssistantReply(string Text, bool Refused = false, bool Truncated = false)
{
    /// <summary>Help sections the answer could draw on, as "Тема › Раздел".</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];
    public IReadOnlyList<string> ToolsUsed { get; init; } = [];
    public AssistantTokenUsage Usage { get; init; } = AssistantTokenUsage.Zero;
    public TimeSpan Elapsed { get; init; }
}

/// <summary>Checks and records how much of the AI quota is used. The web app enforces office and server-wide limits with it.</summary>
public interface IAssistantBudget
{
    /// <summary>Throws <see cref="AssistantProviderException"/> when no more calls are allowed.</summary>
    void EnsureAvailable();

    void Record(AssistantTokenUsage usage);
}

public sealed class AssistantChatOptions
{
    /// <summary>Model calls per user message, tool rounds included.</summary>
    public int MaxToolRounds { get; init; } = 10;

    public AccAIKnowledgeBase? KnowledgeBase { get; init; }
    public IRegulatoryKnowledge Regulatory { get; init; } = NoRegulatoryKnowledge.Instance;
    public IAssistantBudget? Budget { get; init; }

    /// <summary>Help sections sent with each question.</summary>
    public int HelpSections { get; init; } = 3;
}

/// <summary>
/// A conversation with the AI assistant about one company's books. The model reads the books through
/// <see cref="AssistantTools"/>, the program's help through <see cref="AccAIKnowledgeBase"/> and approved legal rules
/// through <see cref="IRegulatoryKnowledge"/>; it can only propose entries, which the user approves in the app.
/// Which model answers is up to the <see cref="IAssistantProvider"/>: Cloudflare Workers AI by default,
/// or Anthropic Claude when an office uses its own key. The history is append-only, so a provider can send
/// earlier turns back unchanged.
/// </summary>
public sealed class AssistantChat
{
    public const string SearchHelpTool = "search_program_help";
    public const string LegalRulesTool = "legal_rules";

    public const string SystemPrompt = """
        You are the assistant inside AccAIWeB, an accounting program for accountants in Bulgaria.
        You help the accountant with the books of the company that is open in the program, and you explain how to use the program.

        How to work:
        - Get every figure from the tools. Never estimate or invent amounts, dates, account codes or contacts.
          If a tool cannot give you something, say so. Calculations (VAT, payroll, depreciation, tax) come from the
          program's own reports and calculators through the tools, never from your own arithmetic or assumptions.
        - Use company_info when you need today's date or the fiscal years. "This month" means the current month from company_info.
        - For a balance of an account in a period use trial_balance with code_prefix, or account_card for the movements.
        - For questions about how to do something in the program (screens, buttons, steps, error messages) use the
          "Program help" excerpts below and search_program_help. Describe only screens and buttons that appear there,
          name them exactly, and mention the screen path, e.g. „Продажби“ (/). If the help does not cover it, say so.
        - Law: you are not a source of law. Cite a legal rule as in force only when legal_rules returns it, with the act,
          article, paragraph, effective date and official source. Never present proposals, drafts or your memory of the law
          as current law. When there is no verified rule, say clearly that you have no verified information and that a
          person should check it.
        - When the user asks you to book something or to categorize an expense, find the accounts with list_accounts
          and call propose_journal_entry. The user approves or rejects it in the program. Never say an entry was
          posted; say it is waiting for their approval. You cannot post to closed years or locked (filed) periods.
        - You cannot change anything else in the program, cannot run SQL or reach the database directly, cannot see other
          companies or offices, and cannot act beyond the user's own rights. Nothing is ever sent to NAP: VAT returns,
          SAF-T files and payroll declarations are created by the user in their own screens and uploaded to NAP by hand.
        - Personal data (ЕГН, IBAN, addresses) is hidden from you on purpose. Do not ask for it.
        - When a case is unclear or depends on facts you don't have, ask a short question or say that a person must check it.
        - Answer in the language the user writes in (usually Bulgarian). Be brief and concrete: lead with the answer,
          show amounts with two decimals and the currency, and use short tables when comparing several rows.
        """;

    private readonly IAssistantProvider _provider;
    private readonly AssistantTools _tools;
    private readonly AssistantChatOptions _options;
    private readonly List<AssistantMessage> _messages = [];
    private readonly IReadOnlyList<AssistantToolSpec> _specs;
    private readonly HashSet<string> _allowed;

    public event Action<AssistantActivity>? Activity;

    public AssistantChat(AssistantTools tools, IAssistantProvider provider, AssistantChatOptions? options = null)
    {
        _tools = tools;
        _provider = provider;
        _options = options ?? new AssistantChatOptions();
        var extra = new List<AssistantToolSpec>();
        if (_options.KnowledgeBase != null) extra.Add(SearchHelpSpec);
        extra.Add(LegalRulesSpec);
        _specs = AssistantTools.Specs.Concat(extra).ToList();
        _allowed = _specs.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
    }

    public IAssistantProvider Provider => _provider;

    /// <summary>Every tool the model is offered: the accounting tools plus the help and legal-rule lookups.</summary>
    public IReadOnlyList<AssistantToolSpec> ToolSpecs => _specs;

    public static readonly AssistantToolSpec SearchHelpSpec = new(SearchHelpTool,
        "Searches the AccAIWeB user guide (Bulgarian) and returns the most relevant sections: screens, buttons, steps and " +
        "common errors. Use it for any question about how to do something in the program.",
        new Dictionary<string, object> { ["query"] = new { type = "string", description = "What the user wants to do, in Bulgarian, e.g. 'издаване на фактура за продажба'." } },
        ["query"]);

    public static readonly AssistantToolSpec LegalRulesSpec = new(LegalRulesTool,
        "Returns normative rules approved in the Regulatory Intelligence Center and in force on a date: value, unit, legal act, " +
        "article, paragraph, State Gazette issue, effective dates and official source. Only these may be cited as current law. " +
        "An empty list means there is no verified information.",
        new Dictionary<string, object>
        {
            ["query"] = new { type = "string", description = "Optional text: rule code, name, act or area, e.g. 'минимална работна заплата' or 'ЗДДС'." },
            ["as_of"] = new { type = "string", format = "date", description = "Date the rule must be in force. Format YYYY-MM-DD. Defaults to today." },
        }, []);

    /// <summary>Sends a user message and runs the model's tool calls until it gives its answer.</summary>
    public async Task<AssistantReply> SendAsync(string text, CancellationToken ct = default)
    {
        var start = _messages.Count;
        _messages.Add(new AssistantUserMessage(text));
        try
        {
            return await RunAsync(text, ct);
        }
        catch
        {
            // Drop the unfinished turn so the next message starts from a valid history.
            _messages.RemoveRange(start, _messages.Count - start);
            throw;
        }
    }

    public void Clear() => _messages.Clear();

    /// <summary>A message for the user about a failed request.</summary>
    public string Describe(Exception e) => _provider.Describe(e);

    private async Task<AssistantReply> RunAsync(string question, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var usage = AssistantTokenUsage.Zero;
        var toolsUsed = new List<string>();
        var help = _options.KnowledgeBase?.Search(question, _options.HelpSections) ?? [];
        var sources = help.Select(h => $"{h.Chunk.Topic} › {h.Chunk.Section}").ToList();
        var system = help.Count == 0 ? SystemPrompt : SystemPrompt + "\n\n" + HelpBlock(help);

        // Help sections count as sources when the answer is about the program, not when it came from the books.
        AssistantReply Done(string text, bool refused = false, bool truncated = false) => new(text, refused, truncated)
        {
            Sources = toolsUsed.Count == 0 || toolsUsed.Contains(SearchHelpTool) ? sources.Distinct().ToList() : [],
            ToolsUsed = toolsUsed, Usage = usage, Elapsed = clock.Elapsed,
        };

        for (int round = 0; round < _options.MaxToolRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            _options.Budget?.EnsureAvailable();
            var response = await _provider.CompleteAsync(new AssistantRequest(system, _specs, _messages), ct);
            if (response.Usage != null)
            {
                usage = usage.Add(response.Usage);
                _options.Budget?.Record(response.Usage);
            }
            _messages.Add(new AssistantModelMessage(response.Text, response.ToolCalls, response.ProviderState));
            var text = response.Text.Trim();

            if (response.Stop == AssistantStop.Refusal)
            {
                AnswerUnrunTools(response.ToolCalls);
                return Done(text.Length > 0 ? text : "Асистентът отказа да отговори на това запитване.", refused: true);
            }
            if (response.Stop == AssistantStop.MaxTokens)
            {
                // A tool input cut off at the limit may still parse, so it is never run.
                AnswerUnrunTools(response.ToolCalls);
                return Done(text + "\n\n(Отговорът беше прекъснат, защото е твърде дълъг.)", truncated: true);
            }
            if (response.ToolCalls.Count == 0)
                return Done(text.Length > 0 ? text : "Асистентът не върна отговор. Опитайте да зададете въпроса отново.");

            // Every tool call gets exactly one result, all in one message.
            var results = new List<AssistantToolResult>();
            foreach (var call in response.ToolCalls)
            {
                string content;
                bool isError = false;
                try
                {
                    // Only the listed tools run; anything else the model names is refused without running.
                    if (!_allowed.Contains(call.Name))
                        throw new AssistantToolException($"Unknown tool '{call.Name}'. Use only the tools you were given.");
                    if (call.InputError is { } error) throw new AssistantToolException(error);
                    Activity?.Invoke(new AssistantActivity(call.Name, Label(call.Name)));
                    toolsUsed.Add(call.Name);
                    content = call.Name switch
                    {
                        SearchHelpTool => SearchHelp(call.Input, sources),
                        LegalRulesTool => await LegalRulesAsync(call.Input, ct),
                        _ => AssistantPrivacy.Mask(await _tools.RunAsync(call.Name, call.Input, ct)),
                    };
                }
                catch (AssistantToolException e)
                {
                    (content, isError) = (e.Message, true);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    (content, isError) = ($"The tool failed: {e.Message}", true);
                }
                results.Add(new AssistantToolResult(call.Id, call.Name, content, isError));
            }
            _messages.Add(new AssistantToolResultsMessage(results));
        }
        // The last round's tool results have no answer yet; the history stays valid because each call has its result.
        return Done($"Асистентът направи {_options.MaxToolRounds} поредни справки, без да стигне до отговор. Опитайте с по-конкретен въпрос.", truncated: true);
    }

    private static string HelpBlock(IReadOnlyList<KnowledgeHit> hits)
    {
        var sb = new StringBuilder("Program help (excerpts from the AccAIWeB user guide that match the question; cite the topic when you use them):\n");
        foreach (var h in hits)
            sb.Append("\n### ").Append(h.Chunk.Topic).Append(" › ").Append(h.Chunk.Section).Append('\n').Append(h.Chunk.Text).Append('\n');
        return sb.ToString();
    }

    private string SearchHelp(IReadOnlyDictionary<string, JsonElement> input, List<string> sources)
    {
        var query = input.TryGetValue("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(query)) throw new AssistantToolException("query is required.");
        var hits = _options.KnowledgeBase!.Search(query, 4);
        sources.AddRange(hits.Select(h => $"{h.Chunk.Topic} › {h.Chunk.Section}"));
        return JsonSerializer.Serialize(new
        {
            results = hits.Select(h => new { topic = h.Chunk.Topic, section = h.Chunk.Section, screens = h.Chunk.Screens, text = h.Chunk.Text }),
            note = hits.Count == 0 ? "Nothing in the user guide matches. Say that the guide does not cover it." : null,
        }, ToolJson);
    }

    private async Task<string> LegalRulesAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct)
    {
        var query = input.TryGetValue("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null;
        var asOf = DateOnly.FromDateTime(DateTime.Today);
        if (input.TryGetValue("as_of", out var d) && d.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(d.GetString()))
        {
            if (!DateOnly.TryParseExact(d.GetString(), "yyyy-MM-dd", out asOf))
                throw new AssistantToolException("as_of must be a date in the format YYYY-MM-DD.");
        }
        var rules = await _options.Regulatory.FindAsync(query, asOf, ct);
        return JsonSerializer.Serialize(new
        {
            as_of = asOf.ToString("yyyy-MM-dd"),
            connected = _options.Regulatory.IsConnected,
            verified_rules = rules.Select(r => new
            {
                code = r.RuleCode, name = r.RuleName, area = r.Area, value = r.Value, unit = r.Unit,
                valid_from = r.ValidFrom.ToString("yyyy-MM-dd"), valid_to = r.ValidTo?.ToString("yyyy-MM-dd"),
                act = r.LegalAct, article = r.LegalArticle, paragraph = r.LegalParagraph,
                state_gazette = r.GazetteIssue, source = r.SourceUrl, version = r.Version, status = r.Status,
            }),
            note = rules.Count > 0 ? null
                : _options.Regulatory.IsConnected
                    ? "No approved rule matches. Say clearly that there is no verified information and a person must check it."
                    : "The Regulatory Intelligence Center is not connected, so there are no verified rules. Say so and recommend checking the official source.",
        }, ToolJson);
    }

    private static readonly JsonSerializerOptions ToolJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Every tool call in the history needs a result in the next message, or both Anthropic and the
    /// OpenAI-compatible APIs reject the next request. Calls that are not run get an error result instead.
    /// </summary>
    private void AnswerUnrunTools(IReadOnlyList<AssistantToolCall> calls)
    {
        if (calls.Count == 0) return;
        _messages.Add(new AssistantToolResultsMessage(calls
            .Select(c => new AssistantToolResult(c.Id, c.Name, "Not run: the response stopped before the tool call was complete.", true))
            .ToList()));
    }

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
        SearchHelpTool => "Търся в ръководството на програмата…",
        LegalRulesTool => "Проверявам одобрените нормативни правила…",
        _ => "Работя…",
    };
}
