using System;
using System.Linq;

using Cleanuparr.Api.Common;
using Cleanuparr.Api.Extensions;
using Cleanuparr.Api.Features.DownloadClient.Contracts.Requests;
using Cleanuparr.Api.Features.DownloadClient.Contracts.Responses;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.Api.Features.DownloadClient.Controllers;

[ApiController]
[Route("api/configuration")]
[Authorize]
public sealed class DownloadClientController : ControllerBase
{
    private readonly ILogger<DownloadClientController> _logger;
    private readonly DataContext _dataContext;
    private readonly IDynamicHttpClientFactory _dynamicHttpClientFactory;
    private readonly IDownloadServiceFactory _downloadServiceFactory;

    public DownloadClientController(
        ILogger<DownloadClientController> logger,
        DataContext dataContext,
        IDynamicHttpClientFactory dynamicHttpClientFactory,
        IDownloadServiceFactory downloadServiceFactory)
    {
        _logger = logger;
        _dataContext = dataContext;
        _dynamicHttpClientFactory = dynamicHttpClientFactory;
        _downloadServiceFactory = downloadServiceFactory;
    }

    [HttpGet("download_client")]
    public async Task<IActionResult> GetDownloadClientConfig()
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            List<DownloadClientConfig> clientConfigs = await _dataContext.DownloadClients
                .AsNoTracking()
                .ToListAsync();

            List<DownloadClientConfigResponse> clients = clientConfigs
                .Where(c => !EnumSentinel.IsUnknown(c.TypeName) && !EnumSentinel.IsUnknown(c.Type))
                .OrderBy(c => c.TypeName)
                .ThenBy(c => c.Name)
                .Select(DownloadClientConfigResponse.From)
                .ToList();

            return Ok(new { clients });
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpPost("download_client")]
    public async Task<IActionResult> CreateDownloadClientConfig([FromBody] CreateDownloadClientRequest newClient)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            newClient.Validate();

            var clientConfig = newClient.ToEntity();
            clientConfig.Validate();

            _dataContext.DownloadClients.Add(clientConfig);
            await _dataContext.SaveChangesAsync();

            return CreatedAtAction(nameof(GetDownloadClientConfig), new { id = clientConfig.Id }, DownloadClientConfigResponse.From(clientConfig));
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpPut("download_client/{id}")]
    public async Task<IActionResult> UpdateDownloadClientConfig(Guid id, [FromBody] UpdateDownloadClientRequest updatedClient)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            updatedClient.Validate();

            var existingClient = await _dataContext.DownloadClients
                .FirstOrDefaultAsync(c => c.Id == id);

            if (existingClient is null)
            {
                return this.ProblemResult(StatusCodes.Status404NotFound, $"Download client with ID {id} not found");
            }

            if (updatedClient.TypeName != existingClient.TypeName)
            {
                throw new CustomValidationException("Download client type cannot be changed");
            }

            var clientToPersist = updatedClient.ApplyTo(existingClient);
            clientToPersist.Validate();

            _dataContext.Entry(existingClient).CurrentValues.SetValues(clientToPersist);
            await _dataContext.SaveChangesAsync();

            // Otherwise the cached handler keeps the old HTTP auth and URL.
            _dynamicHttpClientFactory.UnregisterConfiguration($"DownloadClient_{id}");

            return Ok(DownloadClientConfigResponse.From(clientToPersist));
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpDelete("download_client/{id}")]
    public async Task<IActionResult> DeleteDownloadClientConfig(Guid id)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            var existingClient = await _dataContext.DownloadClients
                .FirstOrDefaultAsync(c => c.Id == id);

            if (existingClient is null)
            {
                return this.ProblemResult(StatusCodes.Status404NotFound, $"Download client with ID {id} not found");
            }

            _dataContext.DownloadClients.Remove(existingClient);
            await _dataContext.SaveChangesAsync();

            var clientName = $"DownloadClient_{id}";
            _dynamicHttpClientFactory.UnregisterConfiguration(clientName);

            _logger.LogInformation("Removed HTTP client configuration for deleted download client {ClientName}", clientName);

            return NoContent();
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpGet("download_client/types")]
    public IActionResult GetDownloadClientTypes()
    {
        List<DownloadClientTypeResponse> types = EnumSentinel.SelectableValues<DownloadClientTypeName>()
            .Select(DownloadClientTypeResponse.From)
            .ToList();

        return Ok(new { types });
    }

    [HttpPost("download_client/test")]
    public async Task<IActionResult> TestDownloadClient([FromBody] TestDownloadClientRequest request)
    {
        try
        {
            request.Validate();

            string? resolvedPassword = null;
            string? resolvedApiKey = null;
            string? resolvedHttpAuthPassword = null;

            if ((request.Password.IsPlaceholder() || request.ApiKey.IsPlaceholder() || request.HttpAuthPassword.IsPlaceholder()) && request.ClientId.HasValue)
            {
                var existingClient = await _dataContext.DownloadClients
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.ClientId.Value && c.TypeName == request.TypeName);

                if (existingClient is null)
                {
                    return this.ProblemResult(StatusCodes.Status404NotFound, $"Download client with ID {request.ClientId.Value} not found");
                }

                string? savedHost = existingClient.Host?.ToString();

                ServerSecretGuard.EnsureSecretEntered(
                    request.Password, existingClient.Password, savedHost, request.Host, "password");
                ServerSecretGuard.EnsureSecretEntered(
                    request.ApiKey, existingClient.ApiKey, savedHost, request.Host, "API key");
                ServerSecretGuard.EnsureSecretEntered(
                    request.HttpAuthPassword, existingClient.HttpAuthPassword, savedHost, request.Host, "HTTP auth password");

                resolvedPassword = request.Password.IsPlaceholder() ? existingClient.Password : null;
                resolvedApiKey = request.ApiKey.IsPlaceholder() ? existingClient.ApiKey : null;
                resolvedHttpAuthPassword = request.HttpAuthPassword.IsPlaceholder() ? existingClient.HttpAuthPassword : null;
            }

            var testConfig = request.ToTestConfig(resolvedPassword, resolvedApiKey, resolvedHttpAuthPassword);
            using var downloadService = _downloadServiceFactory.GetDownloadService(testConfig);
            var healthResult = await downloadService.HealthCheckAsync();

            if (healthResult.IsHealthy)
            {
                return Ok(new
                {
                    Message = $"Connection to {request.TypeName} successful",
                    ResponseTime = healthResult.ResponseTime.TotalMilliseconds
                });
            }

            return this.ProblemResult(StatusCodes.Status400BadRequest, healthResult.ErrorMessage ?? "Connection failed");
        }
        catch (CustomValidationException ex)
        {
            return this.ProblemResult(StatusCodes.Status400BadRequest, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to test {TypeName} client connection", request.TypeName);
            return this.ProblemResult(StatusCodes.Status400BadRequest, $"Connection failed: {ex.Message}");
        }
    }
}
