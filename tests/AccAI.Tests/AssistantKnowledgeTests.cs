using System.Text.Json;
using System.Text.RegularExpressions;
using AccAI.Core.Entities;
using AccAI.Data.Ai;
using AccAI.Data.Ai.Knowledge;
using AccAI.Data.Services;

namespace AccAI.Tests;

/// <summary>A model that follows a script, so the chat loop runs end to end with the real tools and help, offline.</summary>
internal sealed class ScriptedProvider(params Func<AssistantRequest, AssistantCompletion>[] steps) : IAssistantProvider
{
    private int _step;
    public List<AssistantRequest> Requests { get; } = [];
    public string DisplayName => "Скриптиран модел";
    public string Model => "test";

    public Task<AssistantCompletion> CompleteAsync(AssistantRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add(request with { Messages = request.Messages.ToList() });
        return Task.FromResult(steps[Math.Min(_step++, steps.Length - 1)](request));
    }

    public string Describe(Exception e) => e.Message;

    public static AssistantCompletion Call(string name, object input, string id = "c1") =>
        new("", [new AssistantToolCall(id, name, JsonSerializer.SerializeToElement(input).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()))],
            AssistantStop.ToolUse) { Usage = new AssistantTokenUsage(1000, 100) };

    public static AssistantCompletion Answer(string text) => new(text, [], AssistantStop.EndTurn) { Usage = new AssistantTokenUsage(1000, 100) };

    /// <summary>The text of the last tool result the model was given.</summary>
    public static string LastToolResult(AssistantRequest r) =>
        r.Messages.OfType<AssistantToolResultsMessage>().Last().Results.Last().Content;
}

internal sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

public class AssistantKnowledgeTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AccAIWeb.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void BuiltInHelpCoversEveryTopic()
    {
        var kb = AccAIKnowledgeBase.Embedded();
        var topics = kb.Chunks.Select(c => c.Topic).Distinct().ToList();
        Assert.True(topics.Count >= 19, string.Join(", ", topics));
        foreach (var t in new[] { "Главно меню и навигация", "Създаване на офис и фирма", "Сметкоплан", "Счетоводни статии",
                     "Покупки, продажби, фактури и документи", "Банки и плащания", "ДДС", "ТРЗ (заплати)", "Дълготрайни активи",
                     "Материални запаси (склад)", "Приключване на година", "Финансови отчети", "Архивиране и възстановяване", "SAF-T",
                     "Потребители и права", "Често срещани грешки и как да се отстранят" })
            Assert.Contains(t, topics);
        Assert.DoesNotContain(kb.Chunks, c => c.File.Equals("README.md", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Как да издам фактура за продажба в AccAIWeB?", "Как да издам фактура за продажба")]
    [InlineData("Как се добавя подсметка?", "Добавяне на подсметка")]
    [InlineData("Как да внеса банково извлечение?", "Импорт на банково извлечение")]
    [InlineData("Какво значи грешката „Периодът е заключен“?", "„Периодът до … е заключен.“")]
    [InlineData("Как да приключа годината?", "Приключване на годината")]
    [InlineData("Как да добавя нов потребител в офиса?", "Нов потребител")]
    [InlineData("Как да направя SAF-T файл?", "Месечен SAF-T файл")]
    public void SearchFindsTheRightSection(string question, string section)
    {
        var hits = AccAIKnowledgeBase.Embedded().Search(question);
        Assert.NotEmpty(hits);
        Assert.Equal(section, hits[0].Chunk.Section);
    }

    [Fact]
    public void UnrelatedQuestionFindsNothing() =>
        Assert.Empty(AccAIKnowledgeBase.Embedded().Search("рецепта за баница с тиква"));

    [Fact]
    public void HelpOnlyPointsToScreensThatExist()
    {
        var root = RepoRoot();
        var routes = Directory.GetFiles(Path.Combine(root, "src", "AccAI.Web", "Components"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(File.ReadAllLines)
            .Select(l => Regex.Match(l, "^@page \"([^\"]+)\""))
            .Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Contains("/", routes);
        var screens = AccAIKnowledgeBase.Embedded().Chunks.SelectMany(c => c.Screens).Distinct().ToList();
        Assert.Contains("/purchases", screens);
        foreach (var s in screens) Assert.True(routes.Contains(s), $"The help mentions {s}, but no page has that route.");
    }

    [Fact]
    public void HelpNamesOnlyButtonsThatExist()
    {
        // Every quoted label in the invoice steps must appear on a screen: in the Razor markup or the labels it shows.
        var root = RepoRoot();
        var markup = string.Concat(Directory.GetFiles(Path.Combine(root, "src", "AccAI.Web", "Components"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor") || f.EndsWith(".cs"))
            .Append(Path.Combine(root, "src", "AccAI.Data", "Services", "DocumentService.cs"))
            .Select(File.ReadAllText));
        var section = AccAIKnowledgeBase.Embedded().Chunks.Single(c => c.Section == "Как да издам фактура за продажба");
        foreach (Match m in Regex.Matches(section.Text, "„([^“]+)“"))
        {
            var label = m.Groups[1].Value;
            if (label.StartsWith("Без ДДС", StringComparison.Ordinal)) continue; // the totals line is built from parts
            Assert.True(markup.Contains(label, StringComparison.Ordinal), $"„{label}“ is not on any screen.");
        }
    }

    [Fact]
    public async Task FolderIsReindexedAfterAChange()
    {
        var dir = Directory.CreateTempSubdirectory("kb");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "a.md"), "# Тема\n\n## Първи раздел\nТекст за ябълки.\n");
            var kb = AccAIKnowledgeBase.FromFolder(dir.FullName);
            var v1 = kb.Version;
            Assert.Single(kb.Chunks);
            Assert.Empty(kb.Search("круши"));

            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "b.md"), "# Друга\n\n## Втори раздел\nТекст за круши.\n");
            Assert.True(kb.RefreshIfChanged(force: true));
            Assert.NotEqual(v1, kb.Version);
            Assert.Equal("Втори раздел", kb.Search("круши")[0].Chunk.Section);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void LongSectionsAreSplit()
    {
        var text = "# T\n\n## Дълъг\n" + string.Join("\n\n", Enumerable.Range(1, 30).Select(i => $"Параграф {i} " + new string('а', 120)));
        var chunks = AccAIKnowledgeBase.Split("t.md", text).ToList();
        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 1800));
        Assert.All(chunks, c => Assert.Equal("Дълъг", c.Section));
    }
}

public class AssistantFinalScenarioTests
{
    private static AssistantChatOptions Options(AssistantQuota? quota = null, int officeId = 1) => new()
    {
        KnowledgeBase = AccAIKnowledgeBase.Embedded(),
        Budget = quota?.BudgetFor(officeId),
    };

    [Fact]
    public async Task HowToIssueASalesInvoiceIsAnsweredFromTheHelp()
    {
        await using var t = await TestDb.CreateAsync();
        var model = new ScriptedProvider(
            _ => ScriptedProvider.Call(AssistantChat.SearchHelpTool, new { query = "издаване на фактура за продажба" }),
            r =>
            {
                var help = ScriptedProvider.LastToolResult(r);
                Assert.Contains("Нов документ", help);
                return ScriptedProvider.Answer("Отворете „Продажби“ (/), натиснете „Нов документ“, изберете контрагент, попълнете редовете и натиснете „Запиши и осчетоводи“.");
            });
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), model, Options());

        var reply = await chat.SendAsync("Как да издам фактура за продажба в AccAIWeB?");

        // The matching help went with the question, so even a model that does not call the tool sees the real steps.
        var system = model.Requests[0].SystemPrompt;
        Assert.Contains("Program help", system);
        Assert.Contains("Как да издам фактура за продажба", system);
        Assert.Contains("„Запиши и осчетоводи“", system);
        Assert.Contains("(`/`)", system);
        Assert.Contains("Answer in the language the user writes in", system);
        Assert.Contains(reply.Sources, s => s.EndsWith("Как да издам фактура за продажба", StringComparison.Ordinal));
        Assert.Equal([AssistantChat.SearchHelpTool], reply.ToolsUsed);
        Assert.Contains("Нов документ", reply.Text);
        Assert.Equal(new AssistantTokenUsage(2000, 200), reply.Usage);
    }

    [Fact]
    public async Task BalanceOfAccount411ThisMonthComesFromTheTool()
    {
        await using var t = await TestDb.CreateAsync();
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (today.Year != 2026) await new CompanyService(t.Db).OpenFiscalYearAsync(t.Company.Id, today.Year);
        var customer = await t.AddContactAsync();
        var doc = await t.Documents.SaveDraftAsync(new Document
        {
            CompanyId = t.Company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice,
            IssueDate = today, TaxEventDate = today, ContactId = customer.Id,
            Lines = { new DocumentLine { Description = "Услуга", Quantity = 1, UnitPrice = 500m, VatRate = 20, AccountId = (await t.Acc("703")).Id } },
        });
        await t.Documents.PostAsync(doc.Id);
        var first = new DateOnly(today.Year, today.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);

        var model = new ScriptedProvider(
            _ => ScriptedProvider.Call("company_info", new { }),
            r =>
            {
                Assert.Contains(today.ToString("yyyy-MM-dd"), ScriptedProvider.LastToolResult(r));
                return ScriptedProvider.Call("trial_balance", new { from = first.ToString("yyyy-MM-dd"), to = last.ToString("yyyy-MM-dd"), code_prefix = "411" }, "c2");
            },
            r =>
            {
                var tb = JsonDocument.Parse(ScriptedProvider.LastToolResult(r)).RootElement;
                var closing = tb[0].GetProperty("closing_debit").GetDecimal();
                return ScriptedProvider.Answer($"Салдото по сметка 411 Клиенти към {last:dd.MM.yyyy} е {closing:0.00} лв. (дебитно).");
            });
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), model, Options());
        var steps = new List<string>();
        chat.Activity += a => steps.Add(a.ToolName);

        var reply = await chat.SendAsync("Какво е салдото по сметка 411 за този месец?");

        Assert.Equal(["company_info", "trial_balance"], steps);
        Assert.Contains("600.00", reply.Text);
        Assert.Equal(3, model.Requests.Count);
    }

    [Fact]
    public async Task OnlyAllowedToolsRun()
    {
        await using var t = await TestDb.CreateAsync();
        var model = new ScriptedProvider(
            _ => ScriptedProvider.Call("run_sql", new { sql = "DELETE FROM Companies" }),
            r =>
            {
                var result = r.Messages.OfType<AssistantToolResultsMessage>().Last().Results.Single();
                Assert.True(result.IsError);
                Assert.Contains("Unknown tool", result.Content);
                return ScriptedProvider.Answer("Не мога да изпълнявам SQL.");
            });
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), model, Options());
        var ran = new List<string>();
        chat.Activity += a => ran.Add(a.ToolName);

        var reply = await chat.SendAsync("Изтрий всички фирми");

        Assert.Empty(ran);
        Assert.Single(t.Db.Companies);
        Assert.Equal("Не мога да изпълнявам SQL.", reply.Text);
        Assert.DoesNotContain(chat.ToolSpecs, s => s.Name.Contains("sql", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ToolRoundsAreLimitedToTen()
    {
        await using var t = await TestDb.CreateAsync();
        var model = new ScriptedProvider(_ => ScriptedProvider.Call("company_info", new { }));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), model, Options());

        var reply = await chat.SendAsync("?");

        Assert.True(reply.Truncated);
        Assert.Equal(10, model.Requests.Count);
        Assert.Contains("10 поредни справки", reply.Text);
    }

    [Fact]
    public async Task ProposedEntryIsNotPostedWithoutApproval()
    {
        await using var t = await TestDb.CreateAsync();
        await t.AddContactAsync("Офис Консумативи ООД", "200000002");
        var tools = new AssistantTools(t.NewContext, t.Company.Id);
        EntryProposal? shown = null;
        tools.ProposalMade += p => shown = p;
        var model = new ScriptedProvider(
            _ => ScriptedProvider.Call("propose_journal_entry", new
            {
                date = "2026-04-10", description = "Канцеларски материали", reason = "Разход срещу задължение.",
                lines = new object[]
                {
                    new { account_code = "602", debit = 100, credit = 0 },
                    new { account_code = "401", debit = 0, credit = 100, contact = "Офис Консумативи ООД" },
                },
            }),
            _ => ScriptedProvider.Answer("Предложих статия. Тя чака вашето одобрение."));
        var chat = new AssistantChat(tools, model, Options());
        var before = t.Db.JournalEntries.Count();

        await chat.SendAsync("Осчетоводи канцеларски материали за 100 лв.");

        Assert.NotNull(shown);
        Assert.Equal(before, t.Db.JournalEntries.Count());
    }

    [Fact]
    public async Task ProposalIntoAClosedOrLockedPeriodIsRefused()
    {
        await using var t = await TestDb.CreateAsync();
        var fy = t.Db.FiscalYears.Single(f => f.CompanyId == t.Company.Id && f.Year == 2026);
        fy.LockedUntil = new DateOnly(2026, 6, 30);
        await t.Db.SaveChangesAsync();
        var tools = new AssistantTools(t.NewContext, t.Company.Id);
        EntryProposal? shown = null;
        tools.ProposalMade += p => shown = p;

        var ex = await Assert.ThrowsAsync<AssistantToolException>(() => tools.RunAsync("propose_journal_entry",
            JsonSerializer.SerializeToElement(new
            {
                date = "2026-03-10", description = "x", reason = "x",
                lines = new object[] { new { account_code = "602", debit = 10, credit = 0 }, new { account_code = "501", debit = 0, credit = 10 } },
            }).EnumerateObject().ToDictionary(p => p.Name, p => p.Value)));

        Assert.Contains("заключен", ex.Message);
        Assert.Null(shown);
    }
}

public class AssistantSafetyTests
{
    [Fact]
    public void PersonalDataIsMasked()
    {
        var json = JsonSerializer.Serialize(new object[]
        {
            new { name = "Иван Петров", eik = "7501020018", vat_number = "BG7501020018", iban = "BG80BNBG96611020345678", address = "ул. Тест 1", city = "София" },
            new { name = "Фирма ООД", eik = "121684727", vat_number = "BG121684727", number = "0000000123", note = "IBAN BG80BNBG96611020345678" },
        });

        var masked = AssistantPrivacy.Mask(json);

        Assert.DoesNotContain("7501020018", masked);
        Assert.DoesNotContain("BG80BNBG96611020345678", masked);
        Assert.DoesNotContain("ул. Тест", masked);
        Assert.Contains("Иван Петров", masked);
        Assert.Contains("София", masked);
        Assert.Contains("121684727", masked); // a company's ЕИК stays
        Assert.Contains("0000000123", masked); // document numbers stay
        Assert.Contains(AssistantPrivacy.EgnMask, masked);
    }

    [Fact]
    public async Task ToolResultsReachTheModelMasked()
    {
        await using var t = await TestDb.CreateAsync();
        await t.Contacts.SaveAsync(new Contact { CompanyId = t.Company.Id, Name = "Иван Петров", Eik = "7501020018", IsPerson = true, IsCustomer = true });
        var model = new ScriptedProvider(
            _ => ScriptedProvider.Call("find_contacts", new { text = "ван" }), // SQLite lower() leaves Cyrillic as is
            r =>
            {
                var result = ScriptedProvider.LastToolResult(r);
                Assert.Contains("Иван Петров", result);
                Assert.DoesNotContain("7501020018", result);
                return ScriptedProvider.Answer("Намерих Иван Петров.");
            });
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), model);

        Assert.Equal("Намерих Иван Петров.", (await chat.SendAsync("Намери Иван")).Text);
    }

    [Fact]
    public async Task CompaniesAreNeverMixed()
    {
        await using var t = await TestDb.CreateAsync();
        var other = await new CompanyService(t.Db).CreateAsync(new Company { Name = "Друга ООД", Eik = "831641791" }, 2026);
        await t.Contacts.SaveAsync(new Contact { CompanyId = other.Id, Name = "Таен клиент АД", Eik = "200000002", IsCustomer = true });
        var tools = new AssistantTools(t.NewContext, t.Company.Id);

        var contacts = await tools.RunAsync("find_contacts", new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("Таен") });
        var info = await tools.RunAsync("company_info", new Dictionary<string, JsonElement>());

        Assert.DoesNotContain("Таен клиент", contacts);
        Assert.Contains("Тест ЕООД", info);
        Assert.DoesNotContain("Друга ООД", info);
    }

    [Fact]
    public async Task OnlyApprovedVerifiedRulesInForceAreCitable()
    {
        static VerifiedLegalRule Rule(string code, string status, DateOnly from, DateOnly? to = null) =>
            new(code, "Минимална работна заплата", "MinimumWage", 620.20m, "EUR", from, to, "ПМС № 1 от 2026 г.", "чл. 1", "ал. 1", "ДВ бр. 1/2026", "https://dv.parliament.bg/", 1, status);
        var store = new StaticRegulatoryKnowledge(
        [
            (Rule("MW_ACTIVE", "Active", new(2026, 1, 1)), true, null),
            (Rule("MW_DRAFT", "Draft", new(2026, 1, 1)), true, null),
            (Rule("MW_PENDING", "PendingApproval", new(2026, 1, 1)), true, null),
            (Rule("MW_REVIEW", "NeedsLegalReview", new(2026, 1, 1)), true, null),
            (Rule("MW_UNVERIFIED", "Approved", new(2026, 1, 1)), false, null),
            (Rule("MW_FUTURE", "Scheduled", new(2027, 1, 1)), true, new DateOnly(2027, 1, 1)),
            (Rule("MW_OLD", "Superseded", new(2025, 1, 1), new(2025, 12, 31)), true, null),
        ]);

        var found = await store.FindAsync("заплата", new DateOnly(2026, 6, 1));

        Assert.Equal(["MW_ACTIVE"], found.Select(r => r.RuleCode));
        Assert.Equal(["MW_ACTIVE", "MW_FUTURE"], (await store.FindAsync(null, new DateOnly(2027, 2, 1))).Select(r => r.RuleCode));
    }

    [Fact]
    public async Task WithoutVerifiedRulesTheModelIsToldSo()
    {
        await using var t = await TestDb.CreateAsync();
        var model = new ScriptedProvider(
            _ => ScriptedProvider.Call(AssistantChat.LegalRulesTool, new { query = "ДДС ставка" }),
            r =>
            {
                var result = ScriptedProvider.LastToolResult(r);
                Assert.Contains("\"verified_rules\":[]", result);
                Assert.Contains("not connected", result);
                return ScriptedProvider.Answer("Нямам проверена нормативна информация по този въпрос. Проверете официалния източник.");
            });
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), model);

        var reply = await chat.SendAsync("Каква е ставката?");

        Assert.Contains("проверена", reply.Text);
        Assert.Contains("you are not a source of law", model.Requests[0].SystemPrompt);
    }
}

public class AssistantQuotaTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OfficeMessageLimit()
    {
        var q = new AssistantQuota(new AssistantQuotaLimits { MessagesPerOffice = 2, MessagesTotal = 0 }, clock: new FakeClock(Noon));
        Assert.True(q.TryStartMessage(1, out _));
        Assert.True(q.TryStartMessage(1, out _));
        Assert.False(q.TryStartMessage(1, out var why));
        Assert.Contains("офиса", why);
        Assert.True(q.TryStartMessage(2, out _)); // another office is not affected
        Assert.Equal(0, q.StatusFor(1).MessagesLeft);
    }

    [Fact]
    public void GlobalMessageLimit()
    {
        var q = new AssistantQuota(new AssistantQuotaLimits { MessagesPerOffice = 10, MessagesTotal = 3 }, clock: new FakeClock(Noon));
        Assert.True(q.TryStartMessage(1, out _));
        Assert.True(q.TryStartMessage(2, out _));
        Assert.True(q.TryStartMessage(3, out _));
        Assert.False(q.TryStartMessage(4, out var why));
        Assert.Contains("сървъра", why);
    }

    [Fact]
    public void NeuronBudgetsKeepOneOfficeFromUsingEverything()
    {
        // 1,000,000 output tokens = 36,364 Neurons at GLM-4.7-Flash prices.
        var limits = new AssistantQuotaLimits { NeuronsPerOffice = 100, NeuronsTotal = 250 };
        Assert.Equal(36364, limits.Neurons(new AssistantTokenUsage(0, 1_000_000)), 0);
        var q = new AssistantQuota(limits, clock: new FakeClock(Noon));

        q.Record(1, new AssistantTokenUsage(0, 3000)); // ≈109 Neurons
        Assert.Throws<AssistantProviderException>(() => q.EnsureCallAllowed(1));
        q.EnsureCallAllowed(2);
        q.Record(2, new AssistantTokenUsage(0, 2700)); // ≈98
        q.Record(3, new AssistantTokenUsage(0, 1500)); // ≈55, total ≈262
        var ex = Assert.Throws<AssistantProviderException>(() => q.EnsureCallAllowed(4));
        Assert.Contains("Общият", ex.Message);
        Assert.True(ex.IsQuotaExhausted);
        Assert.Null(ex.StatusCode);
    }

    [Fact]
    public void ProviderQuotaStopsEveryoneUntilTheNextUtcDay()
    {
        var clock = new FakeClock(Noon);
        var q = new AssistantQuota(new AssistantQuotaLimits(), clock: clock);
        q.MarkProviderQuotaExhausted();
        Assert.False(q.TryStartMessage(1, out var why));
        Assert.Contains("Cloudflare", why);
        Assert.Throws<AssistantProviderException>(() => q.EnsureCallAllowed(1));

        clock.Now = Noon.AddHours(12); // 00:00 UTC next day
        Assert.True(q.TryStartMessage(1, out _));
        Assert.False(q.StatusFor(1).ProviderQuotaExhausted);
    }

    [Fact]
    public void CountsSurviveARestart()
    {
        var file = Path.Combine(Path.GetTempPath(), $"quota-{Guid.NewGuid():N}.json");
        try
        {
            var clock = new FakeClock(Noon);
            var limits = new AssistantQuotaLimits { MessagesPerOffice = 5 };
            var q1 = new AssistantQuota(limits, file, clock);
            q1.TryStartMessage(7, out _);
            q1.Record(7, new AssistantTokenUsage(10_000, 1_000));

            var q2 = new AssistantQuota(limits, file, clock);
            Assert.Equal(1, q2.StatusFor(7).OfficeMessages);
            Assert.True(q2.StatusFor(7).OfficeNeurons > 90);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task ChatStopsWhenTheBudgetIsUsedUp()
    {
        await using var t = await TestDb.CreateAsync();
        var quota = new AssistantQuota(new AssistantQuotaLimits { NeuronsPerOffice = 5, NeuronsTotal = 0 }, clock: new FakeClock(Noon));
        var model = new ScriptedProvider(
            _ => ScriptedProvider.Call("company_info", new { }) with { Usage = new AssistantTokenUsage(0, 1000) }, // ≈36 Neurons
            _ => ScriptedProvider.Answer("никога"));
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), model,
            new AssistantChatOptions { Budget = quota.BudgetFor(1) });

        var ex = await Assert.ThrowsAsync<AssistantProviderException>(() => chat.SendAsync("?"));

        Assert.True(ex.IsQuotaExhausted);
        Assert.Single(model.Requests); // the second call never went out
    }
}

public class RegulatoryRuleKnowledgeTests
{
    [Fact]
    public async Task OnlyActiveApprovedRulesWithASourceReachTheAssistant()
    {
        await using var t = await TestDb.CreateAsync();
        AccAI.Core.Regulatory.RegulatoryRule Rule(string code, AccAI.Core.Regulatory.RegulatoryApprovalStatus status, int version = 1,
            string? hash = "abc", string? approvedBy = "Проверяващ") => new()
        {
            RuleCode = code, RuleName = "Тестово правило " + code, Category = AccAI.Core.Regulatory.RegulatoryArea.MinimumWage,
            Value = 100 + version, Unit = "EUR", ValidFrom = new DateOnly(2026, 1, 1), LegalAct = "ПМС", LegalArticle = "чл. 1",
            LegalParagraph = "ал. 1", GazetteIssue = "ДВ бр. 1/2026", SourceUrl = "https://dv.parliament.bg/", SourceHash = hash,
            ApprovalStatus = status, ApprovedBy = approvedBy, ApprovedAt = approvedBy == null ? null : DateTime.UtcNow,
            Version = version, CreatedBy = "система", CreatedAt = DateTime.UtcNow,
        };
        t.Db.RegulatoryRules.AddRange(
            Rule("TEST_ACTIVE", AccAI.Core.Regulatory.RegulatoryApprovalStatus.Active, 1),
            Rule("TEST_ACTIVE", AccAI.Core.Regulatory.RegulatoryApprovalStatus.Active, 2),
            Rule("TEST_PENDING", AccAI.Core.Regulatory.RegulatoryApprovalStatus.PendingApproval),
            Rule("TEST_REVIEW", AccAI.Core.Regulatory.RegulatoryApprovalStatus.NeedsLegalReview),
            Rule("TEST_DRAFT", AccAI.Core.Regulatory.RegulatoryApprovalStatus.Draft),
            Rule("TEST_NOHASH", AccAI.Core.Regulatory.RegulatoryApprovalStatus.Active, hash: null),
            Rule("TEST_NOAPPROVER", AccAI.Core.Regulatory.RegulatoryApprovalStatus.Active, approvedBy: null));
        await t.Db.SaveChangesAsync();

        var found = await new RegulatoryRuleKnowledge(t.NewContext).FindAsync("TEST", new DateOnly(2026, 6, 1));

        var rule = Assert.Single(found);
        Assert.Equal("TEST_ACTIVE", rule.RuleCode);
        Assert.Equal(2, rule.Version); // the highest active version
        Assert.Equal("чл. 1", rule.LegalArticle);
        Assert.Empty(await new RegulatoryRuleKnowledge(t.NewContext).FindAsync("TEST", new DateOnly(2025, 6, 1)));
    }
}
