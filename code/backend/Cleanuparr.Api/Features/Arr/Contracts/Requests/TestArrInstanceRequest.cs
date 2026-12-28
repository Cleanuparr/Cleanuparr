using System;
using System.ComponentModel.DataAnnotations;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Shared.Helpers;

namespace Cleanuparr.Api.Features.Arr.Contracts.Requests;

public sealed record TestArrInstanceRequest
{
    [Required]
    public required string Url { get; init; }

    [Required]
    public required string ApiKey { get; init; }

    [Required]
    public required float Version { get; init; }

    public Guid? InstanceId { get; init; }

    public ArrInstance ToTestInstance(string? resolvedApiKey = null)
    {
        var apiKey = resolvedApiKey ?? ApiKey;

        if (apiKey.IsPlaceholder())
        {
            throw new CustomValidationException("API key cannot be a placeholder value");
        }

        return new()
        {
            Enabled = true,
            Name = "Test Instance",
            Url = ArrInstanceRequest.ParseUrl(Url, "URL"),
            ApiKey = apiKey,
            ArrConfigId = Guid.Empty,
            Version = Version,
        };
    }
}
