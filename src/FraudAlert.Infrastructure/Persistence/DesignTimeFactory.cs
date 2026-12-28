using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FraudAlert.Infrastructure.Persistence;

/// <summary>Lets <c>dotnet ef migrations add</c> run without a configured service or a database.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<FraudDbContext>
{
    public FraudDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<FraudDbContext>().UseNpgsql().UseSnakeCaseNamingConvention().Options);
}
