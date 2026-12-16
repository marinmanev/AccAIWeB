using Microsoft.EntityFrameworkCore;

namespace AccAI.Data;

public static class Database
{
    /// <summary>Default location: %LOCALAPPDATA%\AccAI\accai.db</summary>
    public static string DefaultPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AccAI");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "accai.db");
    }

    public static DbContextOptions<AccAIDbContext> SqliteOptions(string path) =>
        new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite($"Data Source={path}").Options;

    /// <summary>Creates the database or upgrades it to the latest schema.</summary>
    public static void Migrate(AccAIDbContext db) => db.Database.Migrate();
}
