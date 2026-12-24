using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaGetto.Core.Entities;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// Writes a feed type as its name, also one of an extension, which <see cref="FeedType"/> has no name for.
/// </summary>
public sealed class FeedTypeJsonConverter : JsonConverter<FeedType>
{
    public override FeedType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number))
        {
            return (FeedType)number;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            var key = reader.GetString();
            return FeedTypeRegistry.TryParse(key, out var type)
                ? type
                : throw new JsonException($"There is no feed type '{key}' on this server.");
        }

        throw new JsonException("A feed type is a string.");
    }

    public override void Write(Utf8JsonWriter writer, FeedType value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(FeedTypeRegistry.GetKey(value));
    }
}
