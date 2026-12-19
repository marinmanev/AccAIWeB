using AccAI.Core.Entities;
using AccAI.Data.Ai;
using AccAI.Data.Ai.Knowledge;
using AccAI.Data.Services;

namespace AccAI.Tests;

/// <summary>Runs only when CLOUDFLARE_ACCOUNT_ID and CLOUDFLARE_API_TOKEN are set in the test environment.</summary>
public sealed class CloudflareFactAttribute : FactAttribute
{
    public CloudflareFactAttribute()
    {
        if (CloudflareIntegrationTests.Options() == null)
            Skip = "Set CLOUDFLARE_ACCOUNT_ID and CLOUDFLARE_API_TOKEN to run the real Cloudflare Workers AI tests.";
    }
}

/// <summary>
/// Calls the real Cloudflare Workers AI API (uses a few hundred Neurons of the free quota). The token comes only from the
/// environment, e.g. <c>CLOUDFLARE_ACCOUNT_ID=… CLOUDFLARE_API_TOKEN=… dotnet test --filter Category=Integration</c>.
/// </summary>
[Trait("Category", "Integration")]
public class CloudflareIntegrationTests
{
    public static CloudflareAiOptions? Options()
    {
        var account = Environment.GetEnvironmentVariable("CLOUDFLARE_ACCOUNT_ID");
        var token = Environment.GetEnvironmentVariable("CLOUDFLARE_API_TOKEN");
        if (string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(token)) return null;
        return new CloudflareAiOptions
        {
            AccountId = account, ApiToken = token,
            Model = Environment.GetEnvironmentVariable("CLOUDFLARE_AI_MODEL") ?? CloudflareAiOptions.DefaultModel,
        };
    }

    private static CloudflareWorkersAiProvider Provider(CloudflareAiOptions? o = null) => new(new HttpClient(), o ?? Options()!);

    [CloudflareFact]
    public async Task ConnectionWorks()
    {
        var reply = await Provider().CompleteAsync(new AssistantRequest("Reply with the single word OK.", [], [new AssistantUserMessage("ping")]), default);
        Assert.False(string.IsNullOrWhiteSpace(reply.Text));
        Assert.NotNull(reply.Usage);
    }

    [CloudflareFact]
    public async Task InvalidTokenIsExplained()
    {
        var o = Options()!;
        var provider = Provider(new CloudflareAiOptions { AccountId = o.AccountId, ApiToken = "invalid-token", MaxRetries = 0 });
        var ex = await Assert.ThrowsAsync<AssistantProviderException>(() =>
            provider.CompleteAsync(new AssistantRequest("x", [], [new AssistantUserMessage("ping")]), default));
        Assert.Contains("CloudflareAI", provider.Describe(ex));
    }

    [CloudflareFact]
    public async Task InvalidAccountIdIsExplained()
    {
        var o = Options()!;
        var provider = Provider(new CloudflareAiOptions { AccountId = "00000000000000000000000000000000", ApiToken = o.ApiToken, MaxRetries = 0 });
        var ex = await Assert.ThrowsAsync<AssistantProviderException>(() =>
            provider.CompleteAsync(new AssistantRequest("x", [], [new AssistantUserMessage("ping")]), default));
        Assert.Contains("CloudflareAI", provider.Describe(ex));
    }

    [CloudflareFact]
    public async Task ExplainsHowToIssueASalesInvoice()
    {
        await using var t = await TestDb.CreateAsync();
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(),
            new AssistantChatOptions { KnowledgeBase = AccAIKnowledgeBase.Embedded() });

        var reply = await chat.SendAsync("Как да издам фактура за продажба в AccAIWeB?");

        Assert.Contains("Нов документ", reply.Text);
        Assert.Contains(reply.Sources, s => s.Contains("фактура за продажба", StringComparison.Ordinal));
    }

    [CloudflareFact]
    public async Task Balance411ThisMonthUsesTheTools()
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
        var chat = new AssistantChat(new AssistantTools(t.NewContext, t.Company.Id), Provider(),
            new AssistantChatOptions { KnowledgeBase = AccAIKnowledgeBase.Embedded() });

        var reply = await chat.SendAsync("Какво е салдото по сметка 411 за този месец?");

        Assert.Contains(reply.ToolsUsed, n => n is "trial_balance" or "account_card");
        Assert.Matches(@"600[,.]00|600", reply.Text);
    }
}
