using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AccAI.Data.Postgres;

/// <summary>
/// The web server's database. Same model as the SQLite one, with its own migrations in this assembly.
/// Add a migration with: dotnet ef migrations add Name -p src/AccAI.Data.Postgres
/// </summary>
public static class PostgresDatabase
{
    public static void Configure(DbContextOptionsBuilder b, string connectionString) =>
        b.UseNpgsql(connectionString, o => o.MigrationsAssembly(typeof(PostgresDatabase).Assembly.GetName().Name));

    public static DbContextOptions<AccAIDbContext> Options(string connectionString)
    {
        var b = new DbContextOptionsBuilder<AccAIDbContext>();
        Configure(b, connectionString);
        return b.Options;
    }
}

/// <summary>Lets "dotnet ef migrations add" build the PostgreSQL context. No server is needed to add a migration.</summary>
public sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<AccAIDbContext>
{
    public AccAIDbContext CreateDbContext(string[] args) =>
        new(PostgresDatabase.Options(Environment.GetEnvironmentVariable("ACCAI_POSTGRES") ?? "Host=localhost;Database=accai;Username=accai"));
}
