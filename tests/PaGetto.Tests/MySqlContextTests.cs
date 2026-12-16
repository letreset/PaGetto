using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PaGetto.Database.MySql;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace PaGetto.Tests;

/// <summary>
/// The migrations run against the server in <c>PAGETTO_TEST_MYSQL</c>, e.g. <c>Server=localhost;User=root;Password=…</c>.
/// </summary>
public class MySqlContextTests
{
    public class RunMigrationsAsync
    {
        private const string ServerVariable = "PAGETTO_TEST_MYSQL";

        [DatabaseFact(ServerVariable)]
        public async Task AppliesEveryMigration_ToNewDatabase()
        {
            await MigrationTest.AppliesToNewDatabaseAsync<MySqlContext>(
                ServerVariable,
                (efOptions, pagettoOptions) => new MySqlContext(efOptions, pagettoOptions));
        }
    }

    public class OnModelCreating
    {
        private const int MaxRowSize = 65535;

        [Fact]
        public void KeepsEveryTableWithinTheRowSizeLimit()
        {
            using var context = new MySqlDesignTimeContextFactory().CreateDbContext([]);

            var tooLarge = context.Model.GetEntityTypes()
                .Select(e => (Table: e.GetTableName(), Size: e.GetProperties().Sum(p => GetMaxBytes(p.GetColumnType()))))
                .Where(t => t.Size > MaxRowSize)
                .ToList();

            Assert.Empty(tooLarge);
        }

        private static int GetMaxBytes(string columnType)
        {
            // utf8mb4 takes up to 4 bytes per character, and a varchar stores its length in 2 more.
            var match = Regex.Match(columnType, @"^(?:var)?char\((\d+)\)$");
            if (match.Success)
            {
                return (int.Parse(match.Groups[1].Value) * 4) + 2;
            }

            // TEXT columns only count with a pointer of 9 to 12 bytes, numbers and dates with 8 at most.
            return 12;
        }
    }
}
