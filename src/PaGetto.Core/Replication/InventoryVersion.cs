namespace PaGetto.Core.Replication;

public class InventoryVersion
{
    public string Version { get; set; }

    public bool Listed { get; set; }

    /// <summary>
    /// Changes when the version's content or metadata does, and is the same on every server for
    /// the same version. The listing is not part of it.
    /// </summary>
    public string Fingerprint { get; set; }
}
