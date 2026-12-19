using System.Text.Json;

namespace AccAI.Data.Ai;

/// <summary>One step of the assistant's work, for the status line in the chat window.</summary>
public sealed record AssistantActivity(string ToolName, string Label);

/// <summary>The assistant's answer to one user message.</summary>
public sealed record AssistantReply(string Text, bool Refused = false, bool Truncated = false);

/// <summary>
/// A conversation with the AI assistant about one company's books. The model reads the books through
/// <see cref="AssistantTools"/>; it can only propose entries, which the user approves in the app.
/// Which model answers is up to the <see cref="IAssistantProvider"/>: Cloudflare Workers AI by default,
/// or Anthropic Claude when an office uses its own key. The history is append-only, so a provider can send
/// earlier turns back unchanged.
/// </summary>
public sealed class AssistantChat
{
    private const int MaxToolRounds = 15;

    public const string SystemPrompt = """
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

    private readonly IAssistantProvider _provider;
    private readonly AssistantTools _tools;
    private readonly List<AssistantMessage> _messages = [];

    public event Action<AssistantActivity>? Activity;

    public AssistantChat(AssistantTools tools, IAssistantProvider provider)
    {
        _tools = tools;
        _provider = provider;
    }

    public IAssistantProvider Provider => _provider;

    /// <summary>Sends a user message and runs the model's tool calls until it gives its answer.</summary>
    public async Task<AssistantReply> SendAsync(string text, CancellationToken ct = default)
    {
        var start = _messages.Count;
        _messages.Add(new AssistantUserMessage(text));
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

    /// <summary>A message for the user about a failed request.</summary>
    public string Describe(Exception e) => _provider.Describe(e);

    private async Task<AssistantReply> RunAsync(CancellationToken ct)
    {
        for (int round = 0; round < MaxToolRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            var response = await _provider.CompleteAsync(new AssistantRequest(SystemPrompt, AssistantTools.Specs, _messages), ct);
            _messages.Add(new AssistantModelMessage(response.Text, response.ToolCalls, response.ProviderState));
            var text = response.Text.Trim();

            if (response.Stop == AssistantStop.Refusal)
            {
                AnswerUnrunTools(response.ToolCalls);
                return new AssistantReply(text.Length > 0 ? text : "Асистентът отказа да отговори на това запитване.", Refused: true);
            }
            if (response.Stop == AssistantStop.MaxTokens)
            {
                // A tool input cut off at the limit may still parse, so it is never run.
                AnswerUnrunTools(response.ToolCalls);
                return new AssistantReply(text + "\n\n(Отговорът беше прекъснат, защото е твърде дълъг.)", Truncated: true);
            }
            if (response.ToolCalls.Count == 0)
                return new AssistantReply(text.Length > 0 ? text : "Асистентът не върна отговор. Опитайте да зададете въпроса отново.");

            // Every tool call gets exactly one result, all in one message.
            var results = new List<AssistantToolResult>();
            foreach (var call in response.ToolCalls)
            {
                Activity?.Invoke(new AssistantActivity(call.Name, Label(call.Name)));
                string content;
                bool isError = false;
                try
                {
                    content = call.InputError is { } error
                        ? throw new AssistantToolException(error)
                        : await _tools.RunAsync(call.Name, call.Input, ct);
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
        return new AssistantReply("Асистентът направи твърде много справки, без да стигне до отговор. Опитайте с по-конкретен въпрос.", Truncated: true);
    }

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
        _ => "Работя…",
    };
}
