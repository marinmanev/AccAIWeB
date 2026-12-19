using System.Net;
using System.Text;
using System.Text.Json;
using AccAI.Data.Ai;

namespace AccAI.Tests;

/// <summary>The chat loop against a fake of Cloudflare's OpenAI-compatible Chat Completions API.</summary>
public class CloudflareAssistantTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _responses = new();
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        public FakeHandler Returns(HttpStatusCode status, string body, TimeSpan? retryAfter = null)
        {
            _responses.Enqueue((_, _) =>
            {
                var r = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                if (retryAfter != null) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter.Value);
                return Task.FromResult(r);
            });
            return this;
        }

        public FakeHandler Hangs()
        {
            _responses.Enqueue(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); });
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Requests) Requests.Add((request, body));
            return await _responses.Dequeue()(request, ct);
        }
    }

    private static readonly CloudflareAiOptions Options = new() { AccountId = "acc123", ApiToken = "secret-token" };

    private static CloudflareWorkersAiProvider Provider(FakeHandler h, CloudflareAiOptions? o = null, AssistantRateLimiter? limiter = null) =>
        new(new HttpClient(h), o ?? Options, limiter, (_, _) => Task.CompletedTask);

    private static string Completion(string finish, string? content, params object[] toolCalls) => JsonSerializer.Serialize(new
    {
        id = "chatcmpl-1", @object = "chat.completion", model = CloudflareAiOptions.DefaultModel,
        choices = new[]
        {
            new
            {
                index = 0, finish_reason = finish,
                message = new { role = "assistant", content, tool_calls = toolCalls.Length == 0 ? null : toolCalls },
            },
        },
        usage = new { prompt_tokens = 10, completion_tokens = 5, total_tokens = 15 },
    });

    private static object Call(string id, string name, object args) =>
        new { id, type = "function", function = new { name, arguments = JsonSerializer.Serialize(args) } };

    [Fact]
    public async Task LoopRunsToolsAndReturnsTheAnswer()
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler()
            .Returns(HttpStatusCode.OK, Completion("tool_calls", null,
                Call("call_1", "company_info", new { }),
                Call("call_2", "account_card", new { account_code = "999", from = "2026-01-01", to = "2026-12-31" })))
            .Returns(HttpStatusCode.OK, Completion("stop", "Фирмата е Тест ЕООД."));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h));
        var steps = new List<string>();
        chat.Activity += a => steps.Add(a.ToolName);

        var reply = await chat.SendAsync("Коя е фирмата?");

        Assert.Equal("Фирмата е Тест ЕООД.", reply.Text);
        Assert.Equal(["company_info", "account_card"], steps);
        Assert.Equal(2, h.Requests.Count);

        var (req, body) = h.Requests[0];
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://api.cloudflare.com/client/v4/accounts/acc123/ai/v1/chat/completions", req.RequestUri!.ToString());
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.Equal("secret-token", req.Headers.Authorization.Parameter);

        var first = JsonDocument.Parse(body).RootElement;
        Assert.Equal("@cf/zai-org/glm-4.7-flash", first.GetProperty("model").GetString());
        Assert.Equal("auto", first.GetProperty("tool_choice").GetString());
        var msgs0 = first.GetProperty("messages");
        Assert.Equal("system", msgs0[0].GetProperty("role").GetString());
        Assert.Contains("AccAI", msgs0[0].GetProperty("content").GetString());
        Assert.Equal("user", msgs0[1].GetProperty("role").GetString());

        // Every accounting tool is offered, with its JSON schema.
        var tools = first.GetProperty("tools");
        Assert.Equal(AssistantTools.Specs.Count + 1, tools.GetArrayLength()); // + legal_rules
        var names = tools.EnumerateArray().Select(x => x.GetProperty("function").GetProperty("name").GetString()).ToList();
        foreach (var n in new[] { "company_info", "list_accounts", "trial_balance", "account_card", "open_items", "find_contacts", "document_register", "vat_return", "financial_statements", "propose_journal_entry", "legal_rules" })
            Assert.Contains(n, names);
        var tb = tools.EnumerateArray().Single(x => x.GetProperty("function").GetProperty("name").GetString() == "trial_balance").GetProperty("function");
        Assert.Equal("object", tb.GetProperty("parameters").GetProperty("type").GetString());
        Assert.Equal("date", tb.GetProperty("parameters").GetProperty("properties").GetProperty("from").GetProperty("format").GetString());
        Assert.Equal(2, tb.GetProperty("parameters").GetProperty("required").GetArrayLength());

        // Second call: the model's tool calls, then one tool message per call, in order.
        var msgs = JsonDocument.Parse(h.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal(5, msgs.GetArrayLength());
        Assert.Equal("assistant", msgs[2].GetProperty("role").GetString());
        Assert.Equal("call_1", msgs[2].GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal("account_card", msgs[2].GetProperty("tool_calls")[1].GetProperty("function").GetProperty("name").GetString());
        Assert.Equal("999", JsonDocument.Parse(msgs[2].GetProperty("tool_calls")[1].GetProperty("function").GetProperty("arguments").GetString()!)
            .RootElement.GetProperty("account_code").GetString());
        Assert.Equal("tool", msgs[3].GetProperty("role").GetString());
        Assert.Equal("call_1", msgs[3].GetProperty("tool_call_id").GetString());
        Assert.Contains("Тест ЕООД", msgs[3].GetProperty("content").GetString());
        Assert.Equal("call_2", msgs[4].GetProperty("tool_call_id").GetString());
        Assert.StartsWith("ERROR:", msgs[4].GetProperty("content").GetString());
    }

    [Fact]
    public async Task MultiTurnConversationKeepsHistory()
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler()
            .Returns(HttpStatusCode.OK, Completion("stop", "Здравейте."))
            .Returns(HttpStatusCode.OK, Completion("stop", "Разбира се."));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h));

        await chat.SendAsync("Здрасти");
        var reply = await chat.SendAsync("Помогни ми");

        Assert.Equal("Разбира се.", reply.Text);
        var msgs = JsonDocument.Parse(h.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal(["system", "user", "assistant", "user"], msgs.EnumerateArray().Select(m => m.GetProperty("role").GetString()).ToArray());
        Assert.Equal("Здравейте.", msgs[2].GetProperty("content").GetString());
    }

    [Fact]
    public async Task TruncatedToolCallIsNotRunAndIsAnsweredNextTime()
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler()
            .Returns(HttpStatusCode.OK, Completion("length", "", Call("call_1", "company_info", new { })))
            .Returns(HttpStatusCode.OK, Completion("stop", "Добре."));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h));
        var ran = false;
        chat.Activity += _ => ran = true;

        var first = await chat.SendAsync("?");
        Assert.True(first.Truncated);
        Assert.False(ran);

        await chat.SendAsync("Пак?");
        var msgs = JsonDocument.Parse(h.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal("tool", msgs[3].GetProperty("role").GetString());
        Assert.Equal("call_1", msgs[3].GetProperty("tool_call_id").GetString());
    }

    [Fact]
    public async Task BadArgumentsGoBackToTheModelAsAnError()
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler()
            .Returns(HttpStatusCode.OK, Completion("tool_calls", null,
                new { id = "call_1", type = "function", function = new { name = "trial_balance", arguments = "{not json" } }))
            .Returns(HttpStatusCode.OK, Completion("stop", "Готово."));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h));

        var reply = await chat.SendAsync("?");

        Assert.Equal("Готово.", reply.Text);
        var tool = JsonDocument.Parse(h.Requests[1].Body).RootElement.GetProperty("messages")[3];
        Assert.Contains("not valid JSON", tool.GetProperty("content").GetString());
    }

    [Fact]
    public void ResponseQuirksAreHandled()
    {
        // Arguments as an object, no tool call id, finish "stop" with tool calls, a <think> block, Cloudflare's "result" wrapper.
        var json = JsonSerializer.Serialize(new
        {
            result = new
            {
                choices = new[]
                {
                    new
                    {
                        finish_reason = "stop",
                        message = new
                        {
                            content = "<think>hmm</think>Проверявам.",
                            tool_calls = new[] { new { function = new { name = "list_accounts", arguments = (object)new { search = "60" } } } },
                        },
                    },
                },
            },
            success = true,
        });

        var c = CloudflareWorkersAiProvider.ParseResponse(json);

        Assert.Equal("Проверявам.", c.Text);
        Assert.Equal(AssistantStop.ToolUse, c.Stop);
        Assert.StartsWith("call_", c.ToolCalls[0].Id);
        Assert.Equal("60", c.ToolCalls[0].Input["search"].GetString());
        Assert.Null(c.ToolCalls[0].InputError);
    }

    [Fact]
    public async Task RateLimitIsRetriedThenSucceeds()
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler()
            .Returns(HttpStatusCode.TooManyRequests, """{"errors":[{"code":3040,"message":"Capacity temporarily exceeded"}],"success":false}""", TimeSpan.FromSeconds(1))
            .Returns(HttpStatusCode.ServiceUnavailable, "upstream error")
            .Returns(HttpStatusCode.OK, Completion("stop", "ОК"));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h));

        var reply = await chat.SendAsync("?");

        Assert.Equal("ОК", reply.Text);
        Assert.Equal(3, h.Requests.Count);
    }

    [Fact]
    public async Task DailyQuotaIsNotRetriedAndIsExplained()
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler().Returns(HttpStatusCode.TooManyRequests,
            """{"errors":[{"code":4006,"message":"you have used up your daily free allocation of 10,000 neurons, please upgrade to Cloudflare's Workers Paid plan"}],"success":false}""");
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h));

        var ex = await Assert.ThrowsAsync<AssistantProviderException>(() => chat.SendAsync("?"));

        Assert.Single(h.Requests);
        Assert.Equal(429, ex.StatusCode);
        Assert.Contains("10 000 Neurons", chat.Describe(ex));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "CloudflareAI:ApiToken")]
    [InlineData(HttpStatusCode.BadRequest, "Invalid model input")]
    [InlineData(HttpStatusCode.NotFound, "не е намерен")]
    public async Task HttpErrorsAreExplained(HttpStatusCode status, string expected)
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler().Returns(status, """{"error":{"message":"Invalid model input","type":"invalid_request_error"}}""");
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h));

        var ex = await Assert.ThrowsAsync<AssistantProviderException>(() => chat.SendAsync("?"));

        Assert.Contains(expected, chat.Describe(ex));
        Assert.DoesNotContain("secret-token", chat.Describe(ex));
    }

    [Fact]
    public async Task SlowServiceTimesOutWithAClearMessage()
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler().Hangs();
        var o = new CloudflareAiOptions { AccountId = "a", ApiToken = "b", TimeoutSeconds = 5, MaxRetries = 0 };
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h, o));

        var ex = await Assert.ThrowsAsync<AssistantProviderException>(() => chat.SendAsync("?"));

        Assert.Contains("не отговори", ex.Message);
    }

    [Fact]
    public async Task StopCancelsTheRequestAndKeepsHistoryValid()
    {
        await using var t = await TestDb.CreateAsync();
        var h = new FakeHandler().Hangs().Returns(HttpStatusCode.OK, Completion("stop", "Да."));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(h));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.SendAsync("?", cts.Token));
        Assert.Equal("Заявката е спряна.", chat.Describe(ex));

        await chat.SendAsync("Пак?");
        var msgs = JsonDocument.Parse(h.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal(2, msgs.GetArrayLength()); // the stopped message was dropped
    }

    [Fact]
    public async Task ServerWideRateLimitRefusesWhenFull()
    {
        var limiter = new AssistantRateLimiter(2);
        await limiter.WaitAsync(TimeSpan.Zero, default);
        await limiter.WaitAsync(TimeSpan.Zero, default);
        var ex = await Assert.ThrowsAsync<AssistantProviderException>(() => limiter.WaitAsync(TimeSpan.Zero, default));
        Assert.Equal(429, ex.StatusCode);

        await new AssistantRateLimiter(0).WaitAsync(TimeSpan.Zero, default); // 0 means no limit
    }

    [Fact]
    public void ConfigurationNeedsAccountAndToken()
    {
        Assert.False(new CloudflareAiOptions().IsConfigured);
        Assert.False(new CloudflareAiOptions { AccountId = "a", ApiToken = "b", Enabled = false }.IsConfigured);
        Assert.True(new CloudflareAiOptions { AccountId = "a", ApiToken = "b" }.IsConfigured);
        Assert.Equal(CloudflareAiOptions.DefaultModel, new CloudflareAiOptions { Model = "" }.ModelOrDefault);
        Assert.DoesNotContain("bbbb", new CloudflareAiOptions { AccountId = "x", ApiToken = "bbbb" }.ToString());
        Assert.Throws<InvalidOperationException>(() => new CloudflareWorkersAiProvider(new HttpClient(), new CloudflareAiOptions()));
    }
}
