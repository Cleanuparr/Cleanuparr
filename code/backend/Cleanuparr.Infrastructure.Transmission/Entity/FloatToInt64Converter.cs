using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Transmission.API.RPC.Entity
{
    /// <summary>
    /// Reads a JSON integer or a float such as 100.0 as a long.
    /// Reads a numeric string too when the options allow reading numbers from strings.
    /// </summary>
    public class FloatToInt64Converter : JsonConverter<long>
    {
        /// <inheritdoc/>
        public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String
                && options.NumberHandling.HasFlag(JsonNumberHandling.AllowReadingFromString))
            {
                string text = reader.GetString()!;
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
                {
                    return parsed;
                }

                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedNumber))
                {
                    return ToInt64(parsedNumber);
                }

                throw new JsonException($"\"{text}\" is not a number.");
            }

            if (reader.TryGetInt64(out long value))
            {
                return value;
            }

            return ToInt64(reader.GetDouble());
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue(value);
        }

        private static long ToInt64(double number)
        {
            try
            {
                return Convert.ToInt64(number);
            }
            catch (OverflowException exception)
            {
                throw new JsonException($"{number} is out of range for a long.", exception);
            }
        }
    }
}
