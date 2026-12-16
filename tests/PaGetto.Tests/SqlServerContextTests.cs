using System.Threading.Tasks;
using PaGetto.Database.SqlServer;

namespace PaGetto.Tests;

/// <summary>
/// Runs against the server in <c>PAGETTO_TEST_SQLSERVER</c>, e.g. <c>Server=localhost;User Id=sa;Password=…;TrustServerCertificate=True</c>.
/// </summary>
public class SqlServerContextTests
{
    public class RunMigrationsAsync
    {
        private const string ServerVariable = "PAGETTO_TEST_SQLSERVER";

        [DatabaseFact(ServerVariable)]
        public async Task AppliesEveryMigration_ToNewDatabase()
        {
            await MigrationTest.AppliesToNewDatabaseAsync<SqlServerContext>(
                ServerVariable,
                (efOptions, pagettoOptions) => new SqlServerContext(efOptions, pagettoOptions));
        }
    }
}
