using System.Text.Json;
using Cleanuparr.Api.Features.Arr.Contracts.Requests;
using Cleanuparr.Api.Features.DownloadCleaner.Contracts.Requests;
using Cleanuparr.Api.Json;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Json;

public class InboundValueValidationTests
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        CleanuparrJsonConfiguration.ConfigureApiInbound(options);
        return options;
    }

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;

    private static string ArrInstance(string version) =>
        $$"""{"name": "a", "url": "http://a", "apiKey": "k", "version": {{version}}}""";

    [Theory]
    [InlineData("1e300")]
    [InlineData("-1e300")]
    [InlineData("\"Infinity\"")]
    [InlineData("\"NaN\"")]
    public void ArrVersion_ThatIsNotFinite_IsRejected(string version)
    {
        JsonException exception = Should.Throw<JsonException>(() => Read<ArrInstanceRequest>(ArrInstance(version)));

        exception.Path.ShouldBe("$.version");
        exception.Message.ShouldStartWith("The JSON value could not be converted to System.Single. Path: $.version");
    }

    [Fact]
    public void ArrVersion_ThatIsFinite_IsRead()
    {
        Read<ArrInstanceRequest>(ArrInstance("4.5")).Version.ShouldBe(4.5f);
    }

    [Fact]
    public void Double_ThatOverflows_IsRejected()
    {
        JsonException exception = Should.Throw<JsonException>(() => Read<SeedingRuleRequest>("""{"maxRatio": 1e400}"""));

        exception.Path.ShouldBe("$.maxRatio");
    }
}
