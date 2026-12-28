using System;
using System.ComponentModel.DataAnnotations;
using Cleanuparr.Api.Common;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Shared.Helpers;

namespace Cleanuparr.Api.Features.Arr.Contracts.Requests;

public sealed record ArrInstanceRequest
{
    public bool Enabled { get; init; } = true;

    [Required]
    public required string Name { get; init; }

    [Required]
    public required string Url { get; init; }

    [Required]
    public required string ApiKey { get; init; }

    [Required]
    public required float Version { get; init; }

    public string? ExternalUrl { get; init; }

    public ArrInstance ToEntity(Guid configId)
    {
        if (ApiKey.IsPlaceholder())
        {
            throw new CustomValidationException("API key is required when creating a new instance");
        }

        return new()
        {
            Enabled = Enabled,
            Name = Name,
            Url = ParseUrl(Url, "URL"),
            ExternalUrl = ExternalUrl is not null ? ParseUrl(ExternalUrl, "External URL") : null,
            ApiKey = ApiKey,
            ArrConfigId = configId,
            Version = Version,
        };
    }

    public void ApplyTo(ArrInstance instance)
    {
        Uri url = ParseUrl(Url, "URL");
        Uri? externalUrl = ExternalUrl is not null ? ParseUrl(ExternalUrl, "External URL") : null;

        ServerSecretGuard.EnsureSecretEntered(
            ApiKey, instance.ApiKey, instance.Url.ToString(), url.ToString(), "API key");

        instance.Enabled = Enabled;
        instance.Name = Name;
        instance.Url = url;
        instance.ExternalUrl = externalUrl;
        instance.ApiKey = ApiKey.IsPlaceholder() ? instance.ApiKey : ApiKey;
        instance.Version = Version;
    }

    internal static Uri ParseUrl(string value, string fieldName)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            throw new CustomValidationException($"{fieldName} is not a valid URL");
        }

        if (uri.UserInfo.Length > 0)
        {
            throw new CustomValidationException(
                $"Credentials in the {fieldName} are not supported. Use the API key field instead.");
        }

        return uri;
    }
}
