using System.Collections;
using System.Reflection;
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

            bool hasNonNullableItems = HasNonNullableItems(property);
            Action<object, object?> originalSet = property.Set;
            property.Set = (obj, value) =>
            {
                if (!IsValid(value) || (hasNonNullableItems && ContainsNull(value)))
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

    private static bool HasNonNullableItems(JsonPropertyInfo property)
    {
        if (property.PropertyType == typeof(string)
            || !property.PropertyType.IsAssignableTo(typeof(IEnumerable))
            || property.AttributeProvider is not PropertyInfo propertyInfo)
        {
            return false;
        }

        NullabilityInfo info = new NullabilityInfoContext().Create(propertyInfo);
        NullabilityInfo? item = info.ElementType ?? (info.GenericTypeArguments is [NullabilityInfo single] ? single : null);
        return item?.ReadState is NullabilityState.NotNull;
    }

    private static bool ContainsNull(object? value) =>
        value is IEnumerable items && items.Cast<object?>().Any(item => item is null);
}
