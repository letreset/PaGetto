using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PaGetto.Core.Conda;

/// <summary>
/// Writes and reads the index of a subdir of a conda channel, <c>{subdir}/repodata.json</c>:
/// <c>{"info": {"subdir": ...}, "packages": {...}, "packages.conda": {...}, "removed": [], "repodata_version": 1}</c>,
/// with the entries of <c>.tar.bz2</c> files in <c>packages</c> and those of <c>.conda</c> files in
/// <c>packages.conda</c>, keyed by file name. The index of a mirror such as conda-forge is hundreds
/// of megabytes, so indexes are merged as streams, token by token, and never read whole.
/// See: https://docs.conda.io/projects/conda-build/en/stable/concepts/generating-index.html
/// </summary>
public static class CondaRepodata
{
    /// <summary>
    /// The section of the entries of <c>.tar.bz2</c> files.
    /// </summary>
    public const string TarBz2Section = "packages";

    /// <summary>
    /// The section of the entries of <c>.conda</c> files.
    /// </summary>
    public const string CondaSection = "packages.conda";

    private const int BufferSize = 1024 * 1024;

    // Flushed to the output once this much is pending.
    private const int FlushBytes = 256 * 1024;

    // The most bytes read after a file name's key to find its entry.
    private const int MaxEntryBytes = 4 * 1024 * 1024;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // Keeps characters such as '+' of local versions as they are.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] Sections = [TarBz2Section, CondaSection];

    /// <summary>
    /// Writes the index of a subdir from its package files.
    /// </summary>
    public static byte[] Write(string subdir, IEnumerable<CondaPackageRecord> records)
    {
        var bySection = records
            .Where(r => r.Subdir == subdir)
            .GroupBy(r => GetSection(r.FileName))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.FileName, StringComparer.Ordinal).ToList());

        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, WriterOptions))
        {
            WriteStart(writer, subdir);
            foreach (var section in Sections)
            {
                writer.WriteStartObject(section);
                foreach (var record in bySection.GetValueOrDefault(section) ?? [])
                {
                    writer.WritePropertyName(record.FileName);
                    record.Entry.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            WriteEnd(writer);
        }

        return output.ToArray();
    }

    /// <summary>
    /// Writes the index of a subdir that has the feed's entries and those of its mirrors. A file
    /// name in the feed's index hides the mirrors' entries of the same name, and of the mirrors
    /// the first that has a file name serves it.
    /// </summary>
    /// <param name="output">Where the index is written.</param>
    /// <param name="subdir">The subdir.</param>
    /// <param name="feedIndex">The feed's own index (see <see cref="Write"/>).</param>
    /// <param name="openMirrorIndexes">Open the index of each mirror, in the mirrors' order. Each is opened once per section.</param>
    /// <param name="includeMirrorEntry">Whether a mirror's entry of a file name is served.</param>
    public static void Merge(
        Stream output,
        string subdir,
        byte[] feedIndex,
        IReadOnlyList<Func<Stream>> openMirrorIndexes,
        Func<string, bool> includeMirrorEntry)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(feedIndex);
        ArgumentNullException.ThrowIfNull(openMirrorIndexes);
        ArgumentNullException.ThrowIfNull(includeMirrorEntry);

        using var writer = new Utf8JsonWriter(output, WriterOptions);
        WriteStart(writer, subdir);
        foreach (var section in Sections)
        {
            writer.WriteStartObject(section);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            using (var feed = new MemoryStream(feedIndex, writable: false))
            {
                CopyEntries(feed, section, writer, seen.Add);
            }

            for (var i = 0; i < openMirrorIndexes.Count; i++)
            {
                // Only an earlier mirror's names hide a later mirror's, so the last one adds none.
                var isLast = i == openMirrorIndexes.Count - 1;
                using var mirror = openMirrorIndexes[i]();
                CopyEntries(mirror, section, writer, name => !(isLast ? seen.Contains(name) : !seen.Add(name)) && includeMirrorEntry(name));
            }

            writer.WriteEndObject();
        }

        WriteEnd(writer);
    }

    /// <summary>
    /// Finds the entry of a file name in an index without reading the whole index: the key is
    /// searched for as text and only its entry is parsed.
    /// </summary>
    /// <param name="index">The index, read from its current position.</param>
    /// <param name="fileName">The file name.</param>
    /// <returns>The entry, or null if the index has no such key.</returns>
    public static JsonObject FindEntryOrNull(Stream index, string fileName)
    {
        ArgumentNullException.ThrowIfNull(index);

        // File names have no characters that JSON escapes.
        var key = Encoding.UTF8.GetBytes($"\"{fileName}\"");
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize + key.Length);
        try
        {
            var length = 0;
            while (true)
            {
                var read = index.ReadAtLeast(buffer.AsSpan(length, BufferSize), BufferSize, throwOnEndOfStream: false);
                length += read;

                var span = buffer.AsSpan(0, length);
                var start = 0;
                while (true)
                {
                    var found = span[start..].IndexOf(key);
                    if (found < 0)
                    {
                        break;
                    }

                    var position = start + found + key.Length;

                    // The key needs the rest of the buffer for its entry: read on from here.
                    var entry = ReadEntryAfterKeyOrNull(buffer, position, length, index, out var isKey);
                    if (isKey)
                    {
                        return entry;
                    }

                    start = position;
                }

                if (read == 0)
                {
                    return null;
                }

                // Keeps the end of the buffer, which may hold the start of the key.
                var keep = Math.Min(length, key.Length - 1);
                buffer.AsSpan(length - keep, keep).CopyTo(buffer);
                length = keep;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static JsonObject ReadEntryAfterKeyOrNull(byte[] buffer, int position, int length, Stream index, out bool isKey)
    {
        // The text after the key, with what follows in the stream, up to the largest entry read.
        var after = new MemoryStream();
        after.Write(buffer, position, length - position);
        var originalPosition = index.CanSeek ? index.Position : -1;
        if (after.Length < MaxEntryBytes)
        {
            var more = new byte[MaxEntryBytes - (int)after.Length];
            var read = index.ReadAtLeast(more, more.Length, throwOnEndOfStream: false);
            after.Write(more, 0, read);
            if (index.CanSeek)
            {
                index.Position = originalPosition;
            }
        }

        var bytes = after.GetBuffer().AsSpan(0, (int)after.Length);
        var colon = 0;
        while (colon < bytes.Length && bytes[colon] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            colon++;
        }

        // A key is followed by a colon; the same text as a value (in "removed") is not.
        isKey = colon < bytes.Length && bytes[colon] == (byte)':';
        if (!isKey)
        {
            return null;
        }

        var reader = new Utf8JsonReader(bytes[(colon + 1)..], isFinalBlock: false, default);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject || !reader.TrySkip())
        {
            return null;
        }

        var end = colon + 1 + (int)reader.BytesConsumed;
        var start = bytes[(colon + 1)..].IndexOf((byte)'{') + colon + 1;
        return JsonNode.Parse(bytes[start..end]) as JsonObject;
    }

    /// <summary>
    /// The section of a file name's entry.
    /// </summary>
    public static string GetSection(string fileName)
    {
        return fileName.EndsWith(CondaFileName.CondaExtension, StringComparison.Ordinal) ? CondaSection : TarBz2Section;
    }

    private static void WriteStart(Utf8JsonWriter writer, string subdir)
    {
        writer.WriteStartObject();
        writer.WriteStartObject("info");
        writer.WriteString("subdir", subdir);
        writer.WriteEndObject();
    }

    private static void WriteEnd(Utf8JsonWriter writer)
    {
        writer.WriteStartArray("removed");
        writer.WriteEndArray();
        writer.WriteNumber("repodata_version", 1);
        writer.WriteEndObject();
        writer.Flush();
    }

    /// <summary>
    /// Copies the entries of a section of an index to <paramref name="writer"/>, reading the index
    /// as a stream of tokens.
    /// </summary>
    private static void CopyEntries(Stream source, string section, Utf8JsonWriter writer, Func<string, bool> include)
    {
        var sectionName = Encoding.UTF8.GetBytes(section);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var length = 0;
            var isFinal = false;
            var state = default(JsonReaderState);
            var phase = Phase.Seeking;
            var copy = false;

            while (true)
            {
                if (!isFinal)
                {
                    var read = source.Read(buffer, length, buffer.Length - length);
                    isFinal = read == 0;
                    length += read;
                }

                var reader = new Utf8JsonReader(buffer.AsSpan(0, length), isFinal, state);
                while (phase != Phase.Done && reader.Read())
                {
                    switch (phase)
                    {
                        case Phase.Seeking:
                            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1 && reader.ValueTextEquals(sectionName))
                            {
                                phase = Phase.SectionName;
                            }

                            break;

                        case Phase.SectionName:
                            phase = reader.TokenType == JsonTokenType.StartObject ? Phase.Entries : Phase.Seeking;
                            break;

                        case Phase.Entries:
                            if (reader.TokenType == JsonTokenType.EndObject)
                            {
                                // The section ends; the rest of the index has nothing for it.
                                phase = Phase.Done;
                            }
                            else if (reader.TokenType == JsonTokenType.PropertyName)
                            {
                                var name = reader.GetString();
                                copy = include(name);
                                if (copy)
                                {
                                    writer.WritePropertyName(name);
                                }

                                phase = Phase.Entry;
                            }

                            break;

                        case Phase.Entry:
                            if (copy)
                            {
                                CopyToken(ref reader, writer);
                            }

                            // An entry ends with the token that brings the reader back to its depth.
                            if (reader.CurrentDepth == 2 && reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray))
                            {
                                phase = Phase.Entries;
                                if (writer.BytesPending > FlushBytes)
                                {
                                    writer.Flush();
                                }
                            }

                            break;
                    }
                }

                if (phase == Phase.Done || isFinal)
                {
                    return;
                }

                var consumed = (int)reader.BytesConsumed;
                state = reader.CurrentState;
                buffer.AsSpan(consumed, length - consumed).CopyTo(buffer);
                length -= consumed;

                if (length == buffer.Length)
                {
                    // A token larger than the buffer.
                    var larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void CopyToken(ref Utf8JsonReader reader, Utf8JsonWriter writer)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                writer.WriteStartObject();
                break;
            case JsonTokenType.EndObject:
                writer.WriteEndObject();
                break;
            case JsonTokenType.StartArray:
                writer.WriteStartArray();
                break;
            case JsonTokenType.EndArray:
                writer.WriteEndArray();
                break;
            case JsonTokenType.PropertyName:
                if (reader.ValueIsEscaped)
                {
                    writer.WritePropertyName(reader.GetString());
                }
                else
                {
                    writer.WritePropertyName(reader.ValueSpan);
                }

                break;
            case JsonTokenType.String:
                if (reader.ValueIsEscaped)
                {
                    writer.WriteStringValue(reader.GetString());
                }
                else
                {
                    writer.WriteStringValue(reader.ValueSpan);
                }

                break;
            case JsonTokenType.Number:
                writer.WriteRawValue(reader.ValueSpan, skipInputValidation: true);
                break;
            case JsonTokenType.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonTokenType.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonTokenType.Null:
                writer.WriteNullValue();
                break;
        }
    }

    private enum Phase
    {
        Seeking,
        SectionName,
        Entries,
        Entry,
        Done,
    }
}
