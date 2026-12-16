using AccAI.Core.Entities;
using AccAI.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Web;

/// <summary>Which Anthropic API key an office's assistant uses: its own (encrypted in the database) or the server's.</summary>
public sealed class AssistantKeys(IDataProtectionProvider protection, AssistantUsage usage)
{
    private readonly IDataProtector _protector = protection.CreateProtector("AccAI.Web.AssistantKey.v1");

    public sealed record Choice(string? Key, bool IsOwn, bool IsServer);

    public async Task<Choice> ForAsync(AppSession s)
    {
        var officeId = s.OfficeId!.Value;
        var stored = await s.Run(x => x.Db.Offices.AsNoTracking().Where(o => o.Id == officeId).Select(o => o.AssistantKeyProtected).SingleAsync());
        if (stored != null)
        {
            try { return new Choice(_protector.Unprotect(stored), true, false); }
            catch (System.Security.Cryptography.CryptographicException) { /* keys were lost: fall back to the server key */ }
        }
        return usage.ServerKey is { } k ? new Choice(k, false, true) : new Choice(null, false, false);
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
