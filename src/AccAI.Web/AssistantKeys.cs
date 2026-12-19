using System.Security.Cryptography;
using System.Text;
using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Ai;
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
    IHttpClientFactory httpClients)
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

    private static string ModelName(string model) => model.Split('/')[^1];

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
