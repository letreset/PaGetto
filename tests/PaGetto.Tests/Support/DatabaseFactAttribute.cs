using System;
using Xunit;

namespace PaGetto.Tests;

/// <summary>
/// A test that needs a database server, whose connection string is in the given environment variable.
/// Skipped without it.
/// </summary>
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute(string connectionStringVariable)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(connectionStringVariable)))
            Skip = $"Set {connectionStringVariable} to the connection string of a test server to run this test.";
    }
}
