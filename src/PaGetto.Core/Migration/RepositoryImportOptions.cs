using System;

namespace PaGetto.Core.Migration;

public class RepositoryImportOptions
{
    public RepositoryManager Manager { get; init; }

    /// <summary>
    /// The server's base URL, e.g. <c>https://example.jfrog.io/artifactory</c> or <c>https://nexus.example.com</c>.
    /// </summary>
    public Uri Url { get; init; }

    /// <summary>
    /// The name (key) of the repository to copy.
    /// </summary>
    public string Repository { get; init; }

    /// <summary>
    /// The slug of the feed that gets the packages. Its type says what the repository must have.
    /// </summary>
    public string Feed { get; init; }

    /// <summary>
    /// The username sent with <see cref="Password"/>, or null.
    /// </summary>
    public string Username { get; init; }

    public string Password { get; init; }

    /// <summary>
    /// An access token sent as a Bearer token instead of a username and password, or null.
    /// </summary>
    public string Token { get; init; }

    /// <summary>
    /// Who imports the repository, for the audit log.
    /// </summary>
    public string Actor { get; init; }
}
