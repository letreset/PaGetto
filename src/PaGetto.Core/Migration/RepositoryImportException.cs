using System;

namespace PaGetto.Core.Migration;

/// <summary>
/// An import that can't start or go on. The message is for the person running it.
/// </summary>
public class RepositoryImportException : Exception
{
    public RepositoryImportException(string message)
        : base(message)
    {
    }

    public RepositoryImportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
