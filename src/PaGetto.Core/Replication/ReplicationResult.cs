using System;
using System.Collections.Generic;

namespace PaGetto.Core.Replication;

/// <summary>
/// What one replication of a feed did.
/// </summary>
public class ReplicationResult
{
    public int Copied { get; set; }

    public int Relisted { get; set; }

    public int Deleted { get; set; }

    public int Tags { get; set; }

    public int Failed { get; set; }

    /// <summary>
    /// The error of the first failure.
    /// </summary>
    public string FirstError { get; set; }

    public bool HasChanges => Copied + Relisted + Deleted + Tags > 0;

    public override string ToString()
    {
        var parts = new List<string>();
        Add(parts, Copied, "copied");
        Add(parts, Relisted, "listed or unlisted");
        Add(parts, Deleted, "deleted");
        Add(parts, Tags, "tags changed");
        if (Failed > 0)
        {
            parts.Add(FormattableString.Invariant($"{Failed} failed, first {FirstError}"));
        }

        return parts.Count == 0 ? "Nothing changed" : string.Join("; ", parts);
    }

    private static void Add(List<string> parts, int count, string what)
    {
        if (count > 0)
        {
            parts.Add(FormattableString.Invariant($"{count} {what}"));
        }
    }
}
