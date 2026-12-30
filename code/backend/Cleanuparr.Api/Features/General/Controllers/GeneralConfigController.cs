using System.Linq;
using System.Threading.Tasks;

using Cleanuparr.Api.DependencyInjection;
using Cleanuparr.Api.Features.Auth;
using Cleanuparr.Api.Features.General.Contracts.Requests;
using Cleanuparr.Api.Features.General.Contracts.Responses;
using Cleanuparr.Infrastructure.Features.DryRun;
using Cleanuparr.Infrastructure.Logging;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Api.Features.General.Controllers;

[ApiController]
[Route("api/configuration")]
[Authorize]
public sealed class GeneralConfigController : ControllerBase
{
    private readonly ILogger<GeneralConfigController> _logger;
    private readonly DataContext _dataContext;
    private readonly DryRunActivity _dryRunActivity;

    public GeneralConfigController(
        ILogger<GeneralConfigController> logger,
        DataContext dataContext,
        DryRunActivity dryRunActivity)
    {
        _logger = logger;
        _dataContext = dataContext;
        _dryRunActivity = dryRunActivity;
    }

    [HttpGet("general")]
    public async Task<IActionResult> GetGeneralConfig()
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            GeneralConfig config = await _dataContext.GeneralConfigs
                .AsNoTracking()
                .FirstAsync();
            return Ok(GeneralConfigResponse.From(config));
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpPut("general")]
    public async Task<IActionResult> UpdateGeneralConfig(
        [FromBody] UpdateGeneralConfigRequest request,
        [FromServices] CurrentPasswordService currentPasswordService)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            GeneralConfig config = await _dataContext.GeneralConfigs
                .FirstAsync();

            UpdateAuthConfigRequest auth = request.Auth ?? new UpdateAuthConfigRequest();
            List<string> trustedNetworks = auth.TrustedNetworks ?? [];

            bool authChanged = auth.DisableAuthForLocalAddresses != config.Auth.DisableAuthForLocalAddresses
                || auth.TrustForwardedHeaders != config.Auth.TrustForwardedHeaders
                || !trustedNetworks.SequenceEqual(config.Auth.TrustedNetworks);

            if (authChanged)
            {
                IActionResult? failure = await currentPasswordService.ValidateAsync(HttpContext);
                if (failure is not null)
                {
                    return failure;
                }
            }

            bool wasDryRun = config.DryRun;

            request.ApplyTo(config, HttpContext.RequestServices, _logger);

            bool dryRunTurnedOff = wasDryRun && !config.DryRun;

            await _dataContext.SaveChangesAsync();

            if (request.LoggingChanged)
            {
                if (request.LoggingLevelOnlyChange)
                {
                    _logger.LogCritical("Setting global log level to {Level}", config.Log.Level);
                    LoggingConfigManager.SetLogLevel(config.Log.Level);
                }
                else
                {
                    _logger.LogCritical("Reconfiguring logger due to configuration changes");
                    LoggingDI.ReconfigureLogging(config.Log);
                }
            }

            if (dryRunTurnedOff)
            {
                _dryRunActivity.RequestPurge();
            }

            return Ok(new { Message = "General configuration updated successfully" });
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpPost("strikes/purge")]
    public async Task<IActionResult> PurgeAllStrikes(
        [FromServices] EventsContext eventsContext)
    {
        var deletedStrikes = await eventsContext.Strikes.ExecuteDeleteAsync();
        var deletedItems = await eventsContext.DownloadItems
            .Where(d => !d.Strikes.Any())
            .ExecuteDeleteAsync();

        _logger.LogWarning("Purged all strikes: {strikes} strikes, {items} download items removed",
            deletedStrikes, deletedItems);

        return Ok(new { DeletedStrikes = deletedStrikes, DeletedItems = deletedItems });
    }
}
