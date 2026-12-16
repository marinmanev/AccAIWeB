using Microsoft.EntityFrameworkCore.Design;

namespace AccAI.Data;

/// <summary>Lets "dotnet ef migrations add" build the context without the app.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AccAIDbContext>
{
    public AccAIDbContext CreateDbContext(string[] args) => new(Database.SqliteOptions("design.db"));
}
