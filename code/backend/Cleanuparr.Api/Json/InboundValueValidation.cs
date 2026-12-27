using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Cleanuparr.Api.Json;

/// <summary>
/// Rejects request values that parse but that the application cannot store or return.
/// </summary>
public static class InboundValueValidation
{
    /// <summary>
    /// Makes each property setter throw a <see cref="JsonException"/> for an invalid value, which gives a 400 response.
    /// </summary>
    /// <param name="typeInfo">The metadata of the type to change.</param>
    public static void RejectInvalidValues(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind is not JsonTypeInfoKind.Object)
        {
            return;
        }

        foreach (JsonPropertyInfo property in typeInfo.Properties)
        {
            if (property.Set is null)
            {
                continue;
            }

            Action<object, object?> originalSet = property.Set;
            property.Set = (obj, value) =>
            {
                if (!IsValid(value))
                {
                    // The serializer adds the message and the path only when the exception has no message.
                    throw new JsonException();
                }

                originalSet(obj, value);
            };
        }
    }

    private static bool IsValid(object? value) => value switch
    {
        float number => float.IsFinite(number),
        double number => double.IsFinite(number),
        Enum member => Enum.IsDefined(member.GetType(), member),
        _ => true,
    };
}
