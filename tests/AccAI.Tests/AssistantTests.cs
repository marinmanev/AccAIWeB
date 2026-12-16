using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AccAI.Core.Entities;
using AccAI.Data.Ai;
using AccAI.Data.Services;
using Anthropic;

namespace AccAI.Tests;

public class AssistantToolTests
{
    private static Dictionary<string, JsonElement> Input(object o) =>
        JsonSerializer.SerializeToElement(o).EnumerateObject().ToDictionary(p => p.Name, p => p.Value);

    private static async Task PostSaleAsync(TestDb t)
    {
        var customer = await t.AddContactAsync();
        var doc = await t.Documents.SaveDraftAsync(new Document
        {
            CompanyId = t.Company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice,
            IssueDate = new DateOnly(2026, 3, 5), TaxEventDate = new DateOnly(2026, 3, 5), ContactId = customer.Id,
            Lines = { new DocumentLine { Description = "Услуга", Quantity = 1, UnitPrice = 500m, VatRate = 20, AccountId = (await t.Acc("703")).Id } },
        });
        await t.Documents.PostAsync(doc.Id);
    }

    [Fact]
    public async Task ReadToolsReturnLedgerFigures()
    {
        await using var t = await TestDb.CreateAsync();
        await PostSaleAsync(t);
        var tools = new AssistantTools(t.NewContext, t.Company.Id);

        var tb = JsonDocument.Parse(await tools.RunAsync("trial_balance", Input(new { from = "2026-01-01", to = "2026-12-31", code_prefix = "411" }))).RootElement;
        Assert.Equal(600m, tb[0].GetProperty("closing_debit").GetDecimal());

        var open = JsonDocument.Parse(await tools.RunAsync("open_items", Input(new { direction = "receivable", as_of = "2026-03-31" }))).RootElement;
        Assert.Equal(600m, open.GetProperty("total").GetDecimal());

        var vat = JsonDocument.Parse(await tools.RunAsync("vat_return", Input(new { year = 2026, month = 3 }))).RootElement;
        Assert.Equal(100m, vat.GetProperty("figures").GetProperty("f20").GetDecimal());

        var info = await tools.RunAsync("company_info", Input(new { }));
        Assert.Contains("Тест ЕООД", info);
    }

    [Fact]
    public async Task BadInputsComeBackAsToolErrors()
    {
        await using var t = await TestDb.CreateAsync();
        var tools = new AssistantTools(t.NewContext, t.Company.Id);
        await Assert.ThrowsAsync<AssistantToolException>(() => tools.RunAsync("trial_balance", Input(new { from = "01.01.2026", to = "2026-12-31" })));
        await Assert.ThrowsAsync<AssistantToolException>(() => tools.RunAsync("account_card", Input(new { account_code = "999", from = "2026-01-01", to = "2026-12-31" })));
        await Assert.ThrowsAsync<AssistantToolException>(() => tools.RunAsync("drop_tables", Input(new { })));
    }

    [Fact]
    public async Task ProposalIsCheckedAndOnlyPostedOnApproval()
    {
        await using var t = await TestDb.CreateAsync();
        var supplier = await t.AddContactAsync("Офис Консумативи ООД", "200000002");
        var tools = new AssistantTools(t.NewContext, t.Company.Id);
        EntryProposal? shown = null;
        tools.ProposalMade += p => shown = p;

        // Unbalanced: rejected with the reason, nothing shown.
        var bad = await Assert.ThrowsAsync<AssistantToolException>(() => tools.RunAsync("propose_journal_entry", Input(new
        {
            date = "2026-04-10", description = "Канцеларски материали", reason = "test",
            lines = new object[]
            {
                new { account_code = "602", debit = 100, credit = 0 },
                new { account_code = "401", debit = 0, credit = 90, contact = "200000002" },
            },
        })));
        Assert.Contains("балансирана", bad.Message);
        Assert.Null(shown);

        var ok = await tools.RunAsync("propose_journal_entry", Input(new
        {
            date = "2026-04-10", description = "Канцеларски материали", reason = "Разход за материали срещу задължение към доставчик.",
            lines = new object[]
            {
                new { account_code = "602", debit = 100, credit = 0 },
                new { account_code = "401", debit = 0, credit = 100, contact = "200000002" },
            },
        }));
        Assert.Contains("shown_to_user_for_approval", ok);
        Assert.NotNull(shown);
        Assert.Equal(supplier.Id, shown!.Lines[1].ContactId);
        Assert.Empty(t.Db.JournalEntries.Where(e => e.Description == "Канцеларски материали"));

        var posted = await AssistantTools.PostAsync(t.Ledger, t.Company.Id, shown);
        Assert.Equal(100m, posted.TotalDebit);
    }
}

/// <summary>Runs the chat loop against a local fake of the Messages API.</summary>
public class AssistantChatTests
{
    private sealed class FakeApi : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Queue<(int Status, string Body)> _responses;
        public List<(string Body, string? Beta)> Requests { get; } = [];
        public string Url { get; }

        public FakeApi(params string[] responses) : this(responses.Select(r => (200, r)).ToArray()) { }

        public FakeApi(params (int Status, string Body)[] responses)
        {
            _responses = new Queue<(int Status, string Body)>(responses);
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); } catch { return; }
                using var reader = new StreamReader(ctx.Request.InputStream);
                lock (Requests) Requests.Add((reader.ReadToEnd(), ctx.Request.Headers["anthropic-beta"]));
                var (status, text) = _responses.Dequeue();
                var body = Encoding.UTF8.GetBytes(text);
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                ctx.Response.Headers["request-id"] = "req_test";
                await ctx.Response.OutputStream.WriteAsync(body);
                ctx.Response.Close();
            }
        }

        public void Dispose() => _listener.Close();
    }

    private static string Message(string stop, params object[] content) => JsonSerializer.Serialize(new
    {
        id = "msg_" + Guid.NewGuid().ToString("N"), type = "message", role = "assistant", model = AssistantChat.Model,
        content, stop_reason = stop, stop_sequence = (string?)null,
        usage = new { input_tokens = 10, output_tokens = 5 },
    });

    [Fact]
    public async Task LoopRunsToolsAndReturnsTheAnswer()
    {
        await using var t = await TestDb.CreateAsync();
        using var api = new FakeApi(
            Message("tool_use",
                new { type = "thinking", thinking = "", signature = "sig1" },
                new { type = "tool_use", id = "toolu_1", name = "company_info", input = new { } },
                new { type = "tool_use", id = "toolu_2", name = "account_card", input = new { account_code = "nope", from = "2026-01-01", to = "2026-12-31" } }),
            Message("end_turn", new { type = "text", text = "Фирмата е Тест ЕООД." }));

        var tools = new AssistantTools(t.NewContext, t.Company.Id);
        var chat = new AssistantChat(tools, new AnthropicClient { ApiKey = "test", BaseUrl = api.Url });
        var steps = new List<string>();
        chat.Activity += a => steps.Add(a.ToolName);

        var reply = await chat.SendAsync("Коя е фирмата?");

        Assert.Equal("Фирмата е Тест ЕООД.", reply.Text);
        Assert.Equal(["company_info", "account_card"], steps);
        Assert.Equal(2, api.Requests.Count);
        Assert.Contains("server-side-fallback-2026-07-01", api.Requests[0].Beta);

        var first = JsonDocument.Parse(api.Requests[0].Body).RootElement;
        Assert.Equal(AssistantChat.Model, first.GetProperty("model").GetString());
        Assert.Equal("default", first.GetProperty("fallbacks").GetString());
        Assert.Equal(AssistantTools.Specs.Count, first.GetProperty("tools").GetArrayLength());
        Assert.Equal("high", first.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("ephemeral", first.GetProperty("system")[0].GetProperty("cache_control").GetProperty("type").GetString());
        var tb = first.GetProperty("tools").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "trial_balance");
        Assert.Equal("object", tb.GetProperty("input_schema").GetProperty("type").GetString());
        Assert.Equal("date", tb.GetProperty("input_schema").GetProperty("properties").GetProperty("from").GetProperty("format").GetString());
        Assert.Equal(2, tb.GetProperty("input_schema").GetProperty("required").GetArrayLength());

        // Second request: the assistant turn sent back unchanged, then one result per tool call.
        var msgs = JsonDocument.Parse(api.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal(3, msgs.GetArrayLength());
        Assert.Equal("sig1", msgs[1].GetProperty("content")[0].GetProperty("signature").GetString());
        var results = msgs[2].GetProperty("content");
        Assert.Equal(2, results.GetArrayLength());
        Assert.Equal("toolu_1", results[0].GetProperty("tool_use_id").GetString());
        Assert.False(results[0].TryGetProperty("is_error", out var e0) && e0.GetBoolean());
        Assert.True(results[1].GetProperty("is_error").GetBoolean());
    }

    [Fact]
    public async Task TruncatedToolCallIsNotRun()
    {
        await using var t = await TestDb.CreateAsync();
        using var api = new FakeApi(Message("max_tokens",
            new { type = "tool_use", id = "toolu_1", name = "company_info", input = new { } }));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), new AnthropicClient { ApiKey = "test", BaseUrl = api.Url });
        var ran = false;
        chat.Activity += _ => ran = true;

        var reply = await chat.SendAsync("?");
        Assert.True(reply.Truncated);
        Assert.False(ran);
    }

    [Fact]
    public async Task NextMessageAfterTruncatedToolCallAnswersIt()
    {
        await using var t = await TestDb.CreateAsync();
        using var api = new FakeApi(
            Message("max_tokens", new { type = "tool_use", id = "toolu_1", name = "company_info", input = new { } }),
            Message("end_turn", new { type = "text", text = "Добре." }));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), new AnthropicClient { ApiKey = "test", BaseUrl = api.Url });

        await chat.SendAsync("?");
        var reply = await chat.SendAsync("Пак?");

        Assert.Equal("Добре.", reply.Text);
        // Without a tool_result for toolu_1 right after it, the real API answers 400.
        var msgs = JsonDocument.Parse(api.Requests[1].Body).RootElement.GetProperty("messages");
        var result = msgs[2].GetProperty("content")[0];
        Assert.Equal("tool_result", result.GetProperty("type").GetString());
        Assert.Equal("toolu_1", result.GetProperty("tool_use_id").GetString());
        Assert.True(result.GetProperty("is_error").GetBoolean());
        Assert.Equal("user", msgs[3].GetProperty("role").GetString());
    }

    private static string Error(string type, string message) =>
        JsonSerializer.Serialize(new { type = "error", error = new { type, message }, request_id = "req_test" });

    [Fact]
    public async Task LowCreditIsExplained()
    {
        await using var t = await TestDb.CreateAsync();
        using var api = new FakeApi((400, Error("invalid_request_error",
            "Your credit balance is too low to access the Anthropic API. Please go to Plans & Billing to upgrade or purchase credits.")));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), new AnthropicClient { ApiKey = "test", BaseUrl = api.Url, MaxRetries = 0 });

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => chat.SendAsync("?"));
        var text = AssistantChat.Describe(ex);
        Assert.Contains("кредит", text);
        Assert.Contains("req_test", text);
    }

    [Fact]
    public async Task OtherBadRequestShowsTheApiMessage()
    {
        await using var t = await TestDb.CreateAsync();
        using var api = new FakeApi((400, Error("invalid_request_error", "messages.0.content: field required")));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), new AnthropicClient { ApiKey = "test", BaseUrl = api.Url, MaxRetries = 0 });

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => chat.SendAsync("?"));
        var text = AssistantChat.Describe(ex);
        Assert.Contains("400", text);
        Assert.Contains("messages.0.content: field required", text);
        Assert.Contains("invalid_request_error", text);
    }
}
