using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shouldly;
using Transmission.API.RPC;
using Transmission.API.RPC.Entity;

namespace Cleanuparr.Infrastructure.Transmission.Tests;

public class TransmissionFloatTolerantFieldsTests
{
    public static IEnumerable<object[]> IntegerFields()
    {
        List<object[]> rows = [];
        foreach (Type type in typeof(Client).Assembly.GetExportedTypes().Where(type => type.IsClass && type.GetConstructor(Type.EmptyTypes) is not null))
        {
            foreach (PropertyInfo property in type.GetProperties())
            {
                JsonPropertyNameAttribute? name = property.GetCustomAttribute<JsonPropertyNameAttribute>();
                Type propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (name is not null && property.CanWrite && (propertyType == typeof(long) || propertyType == typeof(int)))
                {
                    rows.Add([type.FullName!, property.Name, name.Name]);
                }
            }
        }

        return rows;
    }

    private static object? Deserialize(string typeName, string jsonName, string number)
    {
        Type type = typeof(Client).Assembly.GetType(typeName, throwOnError: true)!;
        return JsonSerializer.Deserialize($$"""{"{{jsonName}}": {{number}}}""", type, Client.JsonOptions);
    }

    [Fact]
    public void IntegerFields_ScanFindsProperties()
    {
        IntegerFields().ShouldNotBeEmpty();
    }

    [Theory]
    [MemberData(nameof(IntegerFields))]
    public void Deserialize_WholeFloat_ReadsAsInteger(string typeName, string propertyName, string jsonName)
    {
        object? instance = Deserialize(typeName, jsonName, "7.0");

        Convert.ToInt64(instance!.GetType().GetProperty(propertyName)!.GetValue(instance)).ShouldBe(7L);
    }

    [Theory]
    [MemberData(nameof(IntegerFields))]
    public void Deserialize_FractionalFloat_RoundsHalfToEven(string typeName, string propertyName, string jsonName)
    {
        object? instance = Deserialize(typeName, jsonName, "8.5");

        Convert.ToInt64(instance!.GetType().GetProperty(propertyName)!.GetValue(instance)).ShouldBe(8L);
    }

    [Theory]
    [MemberData(nameof(IntegerFields))]
    public void Deserialize_NumericString_ReadsAsInteger(string typeName, string propertyName, string jsonName)
    {
        object? instance = Deserialize(typeName, jsonName, "\"7\"");

        Convert.ToInt64(instance!.GetType().GetProperty(propertyName)!.GetValue(instance)).ShouldBe(7L);
    }

    [Fact]
    public void Deserialize_NumericStringForDouble_ReadsAsDouble()
    {
        SessionInfo session = JsonSerializer.Deserialize<SessionInfo>("""{"seedRatioLimit": "2.5"}""", Client.JsonOptions)!;

        session.SeedRatioLimit.ShouldBe(2.5);
    }

    [Fact]
    public void Deserialize_NonNumericString_Throws()
    {
        Should.Throw<JsonException>(() => JsonSerializer.Deserialize<SessionInfo>("""{"speed-limit-down": "fast"}""", Client.JsonOptions));
    }
}
