using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Transmission.API.RPC.Entity
{
    /// <summary>
    /// Reads a JSON integer or a float such as 100.0 as an int.
    /// </summary>
    public class FloatToInt32Converter : JsonConverter<int>
    {
        /// <inheritdoc/>
        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TryGetInt32(out int value))
            {
                return value;
            }

            double number = reader.GetDouble();
            try
            {
                return Convert.ToInt32(number);
            }
            catch (OverflowException exception)
            {
                throw new JsonException($"{number} is out of range for an int.", exception);
            }
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue(value);
        }
    }
}
