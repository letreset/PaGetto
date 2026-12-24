using System;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// An extension can't be loaded. The message says which one and why.
/// </summary>
public sealed class FeedTypeExtensionException : Exception
{
    public FeedTypeExtensionException(string message, Exception innerException = null)
        : base(message, innerException)
    {
    }
}
