using System.Net.Mail;
using AccAI.Core.Entities;
using AccAI.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

/// <summary>
/// Sign-up of new accounting offices on the web. Use a context without an office (OfficeId null),
/// because the office doesn't exist yet and e-mail addresses are unique across all offices.
/// </summary>
public class OfficeService(AccAIDbContext db)
{
    /// <summary>Creates an office and its first administrator, whose user name is the e-mail address.</summary>
    public async Task<(Office Office, User Admin)> SignUpAsync(string officeName, string email, string fullName, string password)
    {
        if (db.OfficeId != null) throw new InvalidOperationException("Sign-up needs a context without an office.");
        officeName = officeName.Trim();
        email = email.Trim().ToLowerInvariant();
        var errors = new List<string>();
        if (officeName.Length < 2) errors.Add("Въведете име на офиса.");
        if (!IsEmail(email)) errors.Add("Невалиден имейл адрес.");
        if (string.IsNullOrWhiteSpace(fullName)) errors.Add("Въведете име и фамилия.");
        if (password.Length < 8) errors.Add("Паролата е поне 8 символа.");
        if (errors.Count == 0 && await db.Users.AnyAsync(u => u.UserName == email)) errors.Add("Вече има регистрация с този имейл.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        await using var tx = await db.Database.BeginTransactionAsync();
        var office = new Office { Name = officeName, CreatedUtc = DateTime.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var admin = new User
        {
            OfficeId = office.Id,
            UserName = email,
            FullName = fullName.Trim(),
            Role = UserRole.Admin,
            PasswordHash = PasswordHasher.Hash(password),
        };
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return (office, admin);
    }

    /// <summary>Signs in across all offices. Users of a disabled office are refused.</summary>
    public async Task<User?> AuthenticateAsync(string email, string password)
    {
        if (db.OfficeId != null) throw new InvalidOperationException("Sign-in needs a context without an office.");
        var user = await new UserService(db).AuthenticateAsync(email, password);
        if (user?.OfficeId is not int officeId) return null;
        return await db.Offices.AnyAsync(o => o.Id == officeId && o.IsActive) ? user : null;
    }

    public static bool IsEmail(string s) =>
        s.Length <= 254 && MailAddress.TryCreate(s, out var a) && a.Address == s && s.Contains('.', StringComparison.Ordinal);
}
