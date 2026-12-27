using System.Text.Json;
using Cleanuparr.Api.Features.Arr.Contracts.Requests;
using Cleanuparr.Api.Features.DownloadCleaner.Contracts.Requests;
using Cleanuparr.Api.Features.General.Contracts.Requests;
using Cleanuparr.Api.Features.QueueCleaner.Contracts.Requests;
using Cleanuparr.Api.Features.Seeker.Contracts.Requests;
using Cleanuparr.Api.Json;
using Cleanuparr.Domain.Enums;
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

    [Theory]
    [InlineData("99")]
    [InlineData("-1")]
    [InlineData("\"99\"")]
    public void EnumNumber_WithoutMember_IsRejected(string value)
    {
        JsonException general = Should.Throw<JsonException>(
            () => Read<UpdateGeneralConfigRequest>($$"""{"httpCertificateValidation": {{value}}}"""));
        JsonException seedingRule = Should.Throw<JsonException>(
            () => Read<SeedingRuleRequest>($$"""{"privacyType": {{value}}}"""));

        general.Path.ShouldBe("$.httpCertificateValidation");
        general.Message.ShouldStartWith(
            "The JSON value could not be converted to Cleanuparr.Domain.Enums.CertificateValidationType. Path: $.httpCertificateValidation");
        seedingRule.Path.ShouldBe("$.privacyType");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("\"1\"")]
    [InlineData("\"Private\"")]
    [InlineData("\"private\"")]
    public void EnumMember_ByNumberOrName_IsRead(string value)
    {
        Read<SeedingRuleRequest>($$"""{"privacyType": {{value}}}""").PrivacyType.ShouldBe(TorrentPrivacyType.Private);
    }

    private sealed class ListModel
    {
        public List<string?> NullableItems { get; set; } = [];

        public string[] Array { get; set; } = [];

        public string?[] NullableArray { get; set; } = [];

        public Dictionary<string, string> Map { get; set; } = [];
    }

    [Fact]
    public void NullItem_InTextList_IsRejected()
    {
        JsonException general = Should.Throw<JsonException>(
            () => Read<UpdateGeneralConfigRequest>("""{"ignoredDownloads": ["a", null]}"""));
        JsonException queueCleaner = Should.Throw<JsonException>(
            () => Read<UpdateQueueCleanerConfigRequest>("""{"failedImport": {"patterns": [null]}}"""));

        general.Path.ShouldBe("$.ignoredDownloads");
        general.Message.ShouldStartWith(
            "The JSON value could not be converted to System.Collections.Generic.List`1[System.String]. Path: $.ignoredDownloads");
        queueCleaner.Path.ShouldBe("$.failedImport.patterns");
    }

    [Fact]
    public void NullItem_InObjectList_IsRejected()
    {
        JsonException exception = Should.Throw<JsonException>(
            () => Read<UpdateSeekerConfigRequest>("""{"instances": [null]}"""));

        exception.Path.ShouldBe("$.instances");
    }

    [Fact]
    public void NullItem_InListOfNullableItems_IsRead()
    {
        Read<ListModel>("""{"nullableItems": [null]}""").NullableItems.ShouldBe([null]);
    }

    [Fact]
    public void NullItem_InArray_IsRejected()
    {
        JsonException exception = Should.Throw<JsonException>(() => Read<ListModel>("""{"array": ["a", null]}"""));

        exception.Path.ShouldBe("$.array");
    }

    [Fact]
    public void NullItem_InArrayOfNullableItems_IsRead()
    {
        Read<ListModel>("""{"nullableArray": [null]}""").NullableArray.ShouldBe([null]);
    }

    [Fact]
    public void Dictionary_IsRead()
    {
        Read<ListModel>("""{"map": {"a": "b"}}""").Map["a"].ShouldBe("b");
    }

    [Fact]
    public void TextList_WithoutNullItems_IsRead()
    {
        Read<UpdateGeneralConfigRequest>("""{"ignoredDownloads": ["a", ""]}""").IgnoredDownloads.ShouldBe(["a", ""]);
    }
}
