using System;

namespace PaGetto.Core.Terraform;

/// <summary>
/// Thrown for a published module archive or provider version that is not valid. The message is
/// shown to the person publishing it.
/// </summary>
public class InvalidTerraformPackageException : Exception
{
    public InvalidTerraformPackageException(string message)
        : base(message)
    {
    }

    public InvalidTerraformPackageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
