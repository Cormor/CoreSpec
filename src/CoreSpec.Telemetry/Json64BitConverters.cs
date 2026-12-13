using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoreSpec.Telemetry;

/// <summary>
/// Serializes 64-bit signed integers (e.g. Windows FILETIME CreateTime) as exact decimal strings
/// so IEEE-754 double precision in WebView2 V8 (53-bit mantissa) never rounds away low bits.
/// Deserializes both JSON String and JSON Number for full backward compatibility.
/// </summary>
public sealed class Int64StringJsonConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
            {
                string? raw = reader.GetString()?.Trim();
                if (string.IsNullOrEmpty(raw)) return 0L;
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
                    return parsed;
                throw new JsonException($"Invalid Int64 string value: '{raw}'.");
            }
            case JsonTokenType.Number:
            {
                if (reader.TryGetInt64(out long num))
                    return num;
                throw new JsonException("Int64 JSON number must be an exact 64-bit integer without floating-point loss.");
            }
            case JsonTokenType.Null:
                return 0L;
            default:
                throw new JsonException($"Unexpected token {reader.TokenType} when reading Int64.");
        }
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
    {
        Span<byte> buf = stackalloc byte[24];
        if (Utf8Formatter.TryFormat(value, buf, out int written))
        {
            writer.WriteStringValue(buf[..written]);
        }
        else
        {
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>
/// Serializes 64-bit unsigned integers (e.g. AffinityMask / SystemAffinityMask for >53 core CPUs)
/// as exact decimal strings while accepting both String and Number on deserialization.
/// </summary>
public sealed class UInt64StringJsonConverter : JsonConverter<ulong>
{
    public override ulong Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
            {
                string? raw = reader.GetString()?.Trim();
                if (string.IsNullOrEmpty(raw)) return 0UL;
                if (TryParseStrict(raw, out ulong parsed))
                    return parsed;
                throw new JsonException($"Invalid UInt64 string value: '{raw}'.");
            }
            case JsonTokenType.Number:
            {
                if (reader.TryGetUInt64(out ulong num))
                    return num;
                throw new JsonException("UInt64 JSON number must be an exact 64-bit unsigned integer without floating-point loss.");
            }
            case JsonTokenType.Null:
                return 0UL;
            default:
                throw new JsonException($"Unexpected token {reader.TokenType} when reading UInt64.");
        }
    }

    public static bool TryParseStrict(string? raw, out ulong value)
    {
        value = 0UL;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            span = span[2..];
            return !span.IsEmpty && ulong.TryParse(span, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }
        return ulong.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    public override void Write(Utf8JsonWriter writer, ulong value, JsonSerializerOptions options)
    {
        Span<byte> buf = stackalloc byte[24];
        if (Utf8Formatter.TryFormat(value, buf, out int written))
        {
            writer.WriteStringValue(buf[..written]);
        }
        else
        {
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
        }
    }
}
