using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Transmission.API.RPC.Entity
{
    /// <summary>
    /// Reads a JSON integer or a float such as 100.0 as an int.
    /// Reads a numeric string too when the options allow reading numbers from strings.
    /// </summary>
    public class FloatToInt32Converter : JsonConverter<int>
    {
        /// <inheritdoc/>
        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String
                && options.NumberHandling.HasFlag(JsonNumberHandling.AllowReadingFromString))
            {
                string text = reader.GetString()!;
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                {
                    return parsed;
                }

                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedNumber))
                {
                    return ToInt32(parsedNumber);
                }

                throw new JsonException($"\"{text}\" is not a number.");
            }

            if (reader.TryGetInt32(out int value))
            {
                return value;
            }

            return ToInt32(reader.GetDouble());
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue(value);
        }

        private static int ToInt32(double number)
        {
            try
            {
                return Convert.ToInt32(number);
            }
            catch (OverflowException exception)
            {
                throw new JsonException($"{number} is out of range for an int.", exception);
            }
        }
    }
}
