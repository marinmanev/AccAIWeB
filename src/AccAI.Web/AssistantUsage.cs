using AccAI.Data.Ai;

namespace AccAI.Web;

/// <summary>
/// The server's AI quota: messages and estimated Cloudflare Neurons per office and for the whole server, per UTC day.
/// Offices that use their own API key have no limit. See <see cref="AssistantQuota"/>.
/// </summary>
public sealed class AssistantUsage
{
    public AssistantUsage(IConfiguration config, IWebHostEnvironment env, TimeProvider? clock = null)
    {
        Config = config;
        var limits = new AssistantQuotaLimits
        {
            MessagesPerOffice = config.GetValue("Assistant:DailyMessagesPerOffice", 30),
            MessagesTotal = config.GetValue("Assistant:DailyMessagesTotal", 300),
            NeuronsTotal = config.GetValue("CloudflareAI:DailyNeuronBudget", 9000),
            NeuronsPerOffice = config.GetValue("CloudflareAI:DailyNeuronsPerOffice", 2000),
            InputNeuronsPerMillion = config.GetValue("CloudflareAI:InputNeuronsPerMillionTokens", 5500.0),
            OutputNeuronsPerMillion = config.GetValue("CloudflareAI:OutputNeuronsPerMillionTokens", 36364.0),
        };
        var keysDir = config["DataProtection:KeysPath"] ?? Path.Combine(env.ContentRootPath, "keys");
        var file = config["Assistant:UsageFile"] is { Length: > 0 } f ? f : Path.Combine(keysDir, "assistant-usage.json");
        Quota = new AssistantQuota(limits, file, clock);
    }

    private IConfiguration Config { get; }
    public AssistantQuota Quota { get; }

    public string? ServerKey => Config["Assistant:ApiKey"] is { Length: > 0 } k ? k : null;
    public int DailyLimit => Quota.Limits.MessagesPerOffice;

    public AssistantQuotaStatus StatusFor(int officeId) => Quota.StatusFor(officeId);
}
