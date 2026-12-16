using AccAI.Core.Entities;
using AccAI.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public class UserService(AccAIDbContext db)
{
    public const string DefaultAdminUserName = "marinmanev";
    public const string DefaultAdminPassword = "12435678";

    public Task<bool> AnyUsersAsync() => db.Users.AnyAsync();

    /// <summary>A new database gets the default administrator, so the program can be used right after installing.</summary>
    public async Task EnsureDefaultAdminAsync()
    {
        if (await db.Users.AnyAsync()) return;
        await CreateAsync(DefaultAdminUserName, "Администратор", DefaultAdminPassword, UserRole.Admin);
    }

    public async Task<User> CreateAsync(string userName, string fullName, string password, UserRole role)
    {
        var errors = new List<string>();
        userName = userName.Trim().ToLowerInvariant();
        if (userName.Length < 3) errors.Add("Потребителското име е поне 3 символа.");
        if (password.Length < 8) errors.Add("Паролата е поне 8 символа.");
        // User names are unique across all offices, so look past the office filter.
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.UserName == userName)) errors.Add("Потребителят вече съществува.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        var user = new User { UserName = userName, FullName = fullName, Role = role, PasswordHash = PasswordHasher.Hash(password) };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    /// <summary>Returns the user when the name and password match an active account, otherwise null.</summary>
    public async Task<User?> AuthenticateAsync(string userName, string password)
    {
        userName = userName.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.UserName == userName && u.IsActive);
        return user != null && PasswordHasher.Verify(password, user.PasswordHash) ? user : null;
    }

    public Task<List<User>> ListAsync() => db.Users.AsNoTracking().OrderBy(u => u.UserName).ToListAsync();

    /// <summary>Changes name, role and active flag. The last active administrator can't be demoted or disabled.</summary>
    public async Task UpdateAsync(int userId, string fullName, UserRole role, bool isActive)
    {
        var user = await db.Users.SingleAsync(u => u.Id == userId);
        var losesAdmin = user.Role == UserRole.Admin && user.IsActive && (role != UserRole.Admin || !isActive);
        if (losesAdmin && !await db.Users.AnyAsync(u => u.Id != userId && u.Role == UserRole.Admin && u.IsActive))
            throw new ValidationFailedException(new[] { "Трябва да остане поне един активен администратор." });
        user.FullName = fullName.Trim();
        user.Role = role;
        user.IsActive = isActive;
        await db.SaveChangesAsync();
    }

    /// <summary>Sets a new password. <paramref name="mustChange"/> is used when an administrator resets someone else's.</summary>
    public async Task ChangePasswordAsync(int userId, string newPassword, bool mustChange = false)
    {
        if (newPassword.Length < 8) throw new ValidationFailedException(new[] { "Паролата е поне 8 символа." });
        var user = await db.Users.SingleAsync(u => u.Id == userId);
        if (!mustChange && PasswordHasher.Verify(newPassword, user.PasswordHash))
            throw new ValidationFailedException(new[] { "Новата парола трябва да е различна от старата." });
        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.MustChangePassword = mustChange;
        await db.SaveChangesAsync();
    }
}
