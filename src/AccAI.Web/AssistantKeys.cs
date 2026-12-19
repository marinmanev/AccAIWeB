using System.Security.Cryptography;
using System.Text;
using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Ai;
using AccAI.Data.Ai.Knowledge;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Web;

public enum AssistantBackend
{
    None,
    /// <summary>The server's Cloudflare Workers AI account: free daily quota, the default.</summary>
    Cloudflare,
    /// <summary>Anthropic Claude: an office's own key, or the server's when Cloudflare is not set up.</summary>
    Anthropic,
}

/// <summary>
/// Which AI service an office's assistant uses. In order: the office's own Anthropic key (encrypted in the
/// database), then the server's Cloudflare Workers AI account, then the server's Anthropic key. Secrets stay on the
/// server; the pages only ever see the backend and model names.
/// </summary>
public sealed class AssistantKeys(
    IDataProtectionProvider protection,
    AssistantUsage usage,
    CloudflareAiOptions cloudflare,
    AssistantRateLimiter limiter,
    IHttpClientFactory httpClients,
    AccAIKnowledgeBase knowledge,
    IRegulatoryKnowledge regulatory)
{
    public const string CloudflareHttpClient = "cloudflare-ai";

    private readonly IDataProtector _protector = protection.CreateProtector("AccAI.Web.AssistantKey.v1");

    public sealed record Choice(AssistantBackend Backend, string? AnthropicKey, bool IsOwn)
    {
        public static readonly Choice None = new(AssistantBackend.None, null, false);

        public bool Available => Backend != AssistantBackend.None;

        /// <summary>Uses the server's account, so the daily message limit applies.</summary>
        public bool IsServer => Available && !IsOwn;

        /// <summary>Tells chats apart when the key changes, without keeping the key itself in the page state.</summary>
        public string Id => Backend + ":" + (AnthropicKey == null ? "" :
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AnthropicKey)))[..16]);
    }

    public bool CloudflareConfigured => cloudflare.IsConfigured;
    public string CloudflareModel => cloudflare.ModelOrDefault;

    /// <summary>The backend for offices without their own key.</summary>
    public AssistantBackend ServerBackend =>
        cloudflare.IsConfigured ? AssistantBackend.Cloudflare
        : usage.ServerKey != null ? AssistantBackend.Anthropic
        : AssistantBackend.None;

    public async Task<Choice> ForAsync(AppSession s)
    {
        var officeId = s.OfficeId!.Value;
        var stored = await s.Run(x => x.Db.Offices.AsNoTracking().Where(o => o.Id == officeId).Select(o => o.AssistantKeyProtected).SingleAsync());
        if (stored != null)
        {
            try { return new Choice(AssistantBackend.Anthropic, _protector.Unprotect(stored), true); }
            catch (CryptographicException) { /* keys were lost: fall back to the server's service */ }
        }
        return ServerBackend switch
        {
            AssistantBackend.Cloudflare => new Choice(AssistantBackend.Cloudflare, null, false),
            AssistantBackend.Anthropic => new Choice(AssistantBackend.Anthropic, usage.ServerKey, false),
            _ => Choice.None,
        };
    }

    public IAssistantProvider CreateProvider(Choice choice) => choice.Backend switch
    {
        AssistantBackend.Cloudflare => new CloudflareWorkersAiProvider(httpClients.CreateClient(CloudflareHttpClient), cloudflare, limiter),
        AssistantBackend.Anthropic => new AnthropicAssistantProvider(choice.AnthropicKey),
        _ => throw new InvalidOperationException("No AI service is configured."),
    };

    /// <summary>Shown to the user: the service and model that answer.</summary>
    public string Describe(Choice choice) => choice.Backend switch
    {
        AssistantBackend.Cloudflare => $"Cloudflare Workers AI ({ModelName(cloudflare.ModelOrDefault)})",
        AssistantBackend.Anthropic => $"Anthropic Claude ({AnthropicAssistantProvider.DefaultModel})",
        _ => "няма",
    };

    /// <summary>Provider name and a readable model name, e.g. ("Cloudflare Workers AI", "GLM-4.7 Flash").</summary>
    public (string Provider, string Model) Names(Choice choice) => choice.Backend switch
    {
        AssistantBackend.Cloudflare => ("Cloudflare Workers AI", ReadableModel(cloudflare.ModelOrDefault)),
        AssistantBackend.Anthropic => ("Anthropic Claude", AnthropicAssistantProvider.DefaultModel),
        _ => ("няма", "—"),
    };

    private static string ModelName(string model) => model.Split('/')[^1];

    private static string ReadableModel(string model) =>
        model == CloudflareAiOptions.DefaultModel ? "GLM-4.7 Flash" : ModelName(model);

    /// <summary>The chat's help, legal rules, tool-round limit and (for the server's account) the quota.</summary>
    public AssistantChatOptions ChatOptions(Choice choice, int officeId, AssistantQuota quota) => new()
    {
        KnowledgeBase = knowledge,
        Regulatory = regulatory,
        Budget = choice.IsServer ? quota.BudgetFor(officeId) : null,
    };

    // Connection status, shared by every page on the server.
    private readonly object _healthLock = new();
    public sealed record Health(bool? Ok, string Message, DateTime? AtUtc, TimeSpan? Elapsed);
    public Health LastHealth { get; private set; } = new(null, "Още няма заявки.", null, null);

    public void Report(bool ok, string message, TimeSpan? elapsed)
    {
        lock (_healthLock) LastHealth = new Health(ok, message, DateTime.UtcNow, elapsed);
    }

    /// <summary>Sends a tiny request with no tools and no company data. Costs a few Neurons.</summary>
    public async Task<Health> TestAsync(Choice choice, CancellationToken ct = default)
    {
        if (!choice.Available) return new Health(false, "Няма настроен AI модел.", DateTime.UtcNow, null);
        var provider = CreateProvider(choice);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var reply = await provider.CompleteAsync(new AssistantRequest(
                "You check the connection. Reply with the single word OK.", [], [new AssistantUserMessage("ping")]), ct);
            var (name, model) = Names(choice);
            var text = reply.Text.Trim();
            Report(true, "Връзката работи.", clock.Elapsed);
            return new Health(true, $"Връзката с {name} ({model}) работи. Отговор: „{(text.Length > 40 ? text[..40] + "…" : text)}“.", DateTime.UtcNow, clock.Elapsed);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var message = provider.Describe(e);
            Report(false, message, clock.Elapsed);
            return new Health(false, message, DateTime.UtcNow, clock.Elapsed);
        }
    }

    public async Task SaveAsync(AppSession s, string? key)
    {
        s.RequireAdmin();
        var officeId = s.OfficeId!.Value;
        await s.Run(async x =>
        {
            var office = await x.Db.Offices.SingleAsync(o => o.Id == officeId);
            office.AssistantKeyProtected = string.IsNullOrWhiteSpace(key) ? null : _protector.Protect(key.Trim());
            await x.Db.SaveChangesAsync();
        });
    }
}
