using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace PaGetto.Tests;

/// <summary>
/// Applies a provider's migrations to a new database on the server of a connection string
/// (see <see cref="DatabaseFactAttribute"/>), and deletes the database again.
/// </summary>
internal static class MigrationTest
{
    public static async Task AppliesToNewDatabaseAsync<TContext>(
        string connectionStringVariable,
        Func<DbContextOptions<TContext>, IOptionsSnapshot<PaGettoOptions>, TContext> createContext)
        where TContext : AbstractContext<TContext>
    {
        var connectionString = new DbConnectionStringBuilder
        {
            ConnectionString = Environment.GetEnvironmentVariable(connectionStringVariable)
        };
        connectionString["Database"] = $"pagetto_test_{Guid.NewGuid():N}";

        var options = new Mock<IOptionsSnapshot<PaGettoOptions>>();
        options.Setup(o => o.Value).Returns(new PaGettoOptions
        {
            Database = new DatabaseOptions { ConnectionString = connectionString.ConnectionString }
        });

        await using var context = createContext(new DbContextOptions<TContext>(), options.Object);
        try
        {
            await context.RunMigrationsAsync(CancellationToken.None);

            Assert.NotEmpty(await context.Database.GetAppliedMigrationsAsync());
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }
    }
}
