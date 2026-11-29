using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Transmission.API.RPC.Entity
{
    /// <summary>
    /// Reads a JSON integer or a float such as 100.0 as a long.
    /// </summary>
    public class FloatToInt64Converter : JsonConverter<long>
    {
        /// <inheritdoc/>
        public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TryGetInt64(out long value))
            {
                return value;
            }

            double number = reader.GetDouble();
            try
            {
                return Convert.ToInt64(number);
            }
            catch (OverflowException exception)
            {
                throw new JsonException($"{number} is out of range for a long.", exception);
            }
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue(value);
        }
    }
}
