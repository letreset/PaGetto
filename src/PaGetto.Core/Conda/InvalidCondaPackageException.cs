using System;

namespace PaGetto.Core.Conda;

/// <summary>
/// Thrown for an uploaded conda package that is not valid. The message is shown to the person
/// uploading it.
/// </summary>
public class InvalidCondaPackageException : Exception
{
    public InvalidCondaPackageException(string message)
        : base(message)
    {
    }

    public InvalidCondaPackageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
