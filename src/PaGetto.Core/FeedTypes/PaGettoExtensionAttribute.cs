using System;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// Marks an assembly as a PaGetto extension and states the version of the extension contract it was
/// built against:
/// <c>[assembly: PaGettoExtension(PaGettoExtensionAttribute.CurrentContractVersion)]</c>.
/// The constant is compiled into the extension, so the server can tell whether it still supports it.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class PaGettoExtensionAttribute : Attribute
{
    /// <summary>
    /// The version of the extension contract of this version of PaGetto. It is raised when an
    /// extension can use something new, or when a change breaks existing extensions.
    /// </summary>
    public const int CurrentContractVersion = 1;

    /// <summary>
    /// The oldest contract version this version of PaGetto still loads. It is raised to
    /// <see cref="CurrentContractVersion"/> when a change breaks existing extensions.
    /// </summary>
    public const int OldestSupportedContractVersion = 1;

    public PaGettoExtensionAttribute(int contractVersion)
    {
        ContractVersion = contractVersion;
    }

    public int ContractVersion { get; }
}
