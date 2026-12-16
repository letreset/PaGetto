using System.Threading.Tasks;
using PaGetto.Database.PostgreSql;

namespace PaGetto.Tests;

/// <summary>
/// Runs against the server in <c>PAGETTO_TEST_POSTGRESQL</c>, e.g. <c>Host=localhost;Username=postgres;Password=…</c>.
/// </summary>
public class PostgreSqlContextTests
{
    public class RunMigrationsAsync
    {
        private const string ServerVariable = "PAGETTO_TEST_POSTGRESQL";

        [DatabaseFact(ServerVariable)]
        public async Task AppliesEveryMigration_ToNewDatabase()
        {
            await MigrationTest.AppliesToNewDatabaseAsync<PostgreSqlContext>(
                ServerVariable,
                (efOptions, pagettoOptions) => new PostgreSqlContext(efOptions, pagettoOptions));
        }
    }
}
