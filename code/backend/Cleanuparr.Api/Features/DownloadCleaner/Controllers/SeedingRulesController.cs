using Cleanuparr.Api.Extensions;
using Cleanuparr.Api.Features.DownloadCleaner.Contracts.Requests;
using Cleanuparr.Api.Features.DownloadCleaner.Contracts.Responses;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Api.Features.DownloadCleaner.Controllers;

[ApiController]
[Route("api/seeding-rules")]
[Authorize]
public class SeedingRulesController : ControllerBase
{
    private readonly ILogger<SeedingRulesController> _logger;
    private readonly DataContext _dataContext;

    public SeedingRulesController(
        ILogger<SeedingRulesController> logger,
        DataContext dataContext)
    {
        _logger = logger;
        _dataContext = dataContext;
    }

    [HttpGet("{downloadClientId}")]
    public async Task<IActionResult> GetSeedingRules(Guid downloadClientId)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            var client = await _dataContext.DownloadClients
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == downloadClientId);

            if (client is null)
            {
                return this.ProblemResult(StatusCodes.Status404NotFound, $"Download client with ID {downloadClientId} not found");
            }

            var rules = await SeedingRuleHelper.GetForClientAsync(_dataContext, client);

            return Ok(rules.Select(SeedingRuleResponse.From));
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpPost("{downloadClientId}")]
    public async Task<IActionResult> CreateSeedingRule(Guid downloadClientId, [FromBody] SeedingRuleRequest ruleDto)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            var client = await _dataContext.DownloadClients
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == downloadClientId);

            if (client is null)
            {
                return this.ProblemResult(StatusCodes.Status404NotFound, $"Download client with ID {downloadClientId} not found");
            }

            if (!client.TypeName.SupportsCapability(DownloadClientCapability.SeedingCleanup))
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, $"Seeding rules are not supported for {client.TypeName}");
            }

            var existingRules = await SeedingRuleHelper.GetForClientAsync(_dataContext, client);

            if (ruleDto.Priority.HasValue && existingRules.Any(r => r.Priority == ruleDto.Priority.Value))
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, $"A seeding rule with priority {ruleDto.Priority.Value} already exists for this client");
            }

            int priority = ruleDto.Priority ?? (existingRules.Count == 0 ? 1 : existingRules.Max(r => r.Priority) + 1);

            var rule = CreateRule(client.TypeName, client.Id, ruleDto, priority);
            rule.Validate();

            AddRuleToDbSet(rule);
            await _dataContext.SaveChangesAsync();

            _logger.LogInformation("Created seeding rule: {RuleName} with ID: {RuleId} for client {ClientId}",
                rule.Name, rule.Id, downloadClientId);

            return CreatedAtAction(nameof(GetSeedingRules), new { downloadClientId }, SeedingRuleResponse.From(rule));
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> UpdateSeedingRule(Guid id, [FromBody] SeedingRuleRequest ruleDto)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            var (existingRule, _) = await SeedingRuleHelper.FindByIdAsync(_dataContext, id);

            if (existingRule is null)
            {
                return this.ProblemResult(StatusCodes.Status404NotFound, $"Seeding rule with ID {id} not found");
            }

            existingRule.Name = ruleDto.Name.Trim();
            existingRule.Categories = SanitizeStringList(ruleDto.Categories);
            existingRule.TrackerPatterns = SanitizeStringList(ruleDto.TrackerPatterns);
            existingRule.PrivacyType = ruleDto.PrivacyType;
            existingRule.MaxRatio = ruleDto.MaxRatio;
            existingRule.MinSeedTime = ruleDto.MinSeedTime;
            existingRule.MaxSeedTime = ruleDto.MaxSeedTime;
            existingRule.DeleteSourceFiles = ruleDto.DeleteSourceFiles;
            existingRule.Action = ruleDto.Action;
            // Priority is intentionally NOT updated here — use the reorder endpoint

            if (existingRule is ITagFilterable tagFilterable)
            {
                tagFilterable.TagsAny = SanitizeStringList(ruleDto.TagsAny);
                tagFilterable.TagsAll = SanitizeStringList(ruleDto.TagsAll);
            }

            if (existingRule is ISeedersFilterable seedersFilterable)
            {
                seedersFilterable.MinSeeders = ruleDto.MinSeeders;
            }

            if (existingRule is IInactivityFilterable inactivityFilterable)
            {
                inactivityFilterable.MaxInactiveDays = ruleDto.MaxInactiveDays;
            }

            existingRule.Validate();

            await _dataContext.SaveChangesAsync();

            _logger.LogInformation("Updated seeding rule: {RuleName} with ID: {RuleId}", existingRule.Name, id);

            return Ok(SeedingRuleResponse.From(existingRule));
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpPut("{downloadClientId}/reorder")]
    public async Task<IActionResult> ReorderSeedingRules(Guid downloadClientId, [FromBody] ReorderSeedingRulesRequest request)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            var client = await _dataContext.DownloadClients
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == downloadClientId);

            if (client is null)
            {
                return this.ProblemResult(StatusCodes.Status404NotFound, $"Download client with ID {downloadClientId} not found");
            }

            List<ISeedingRule> rules = await SeedingRuleHelper.GetForClientTrackedAsync(_dataContext, client);

            if (request.OrderedIds.Distinct().Count() != request.OrderedIds.Count)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Duplicate rule IDs are not allowed");
            }

            if (request.OrderedIds.Count != rules.Count)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, $"Expected {rules.Count} rule IDs but received {request.OrderedIds.Count}. All rules must be included.");
            }

            foreach (Guid id in request.OrderedIds.Where(id => rules.All(r => r.Id != id)))
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, $"Rule with ID {id} not found for client {downloadClientId}");
            }

            int priority = 1;
            var lookup = rules.ToDictionary(r => r.Id);

            foreach (var id in request.OrderedIds)
            {
                lookup[id].Priority = priority++;
            }

            await _dataContext.SaveChangesAsync();

            _logger.LogInformation("Reordered {Count} seeding rules for client {ClientId}", rules.Count, downloadClientId);

            return NoContent();
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteSeedingRule(Guid id)
    {
        await DataContext.Lock.WaitAsync();
        try
        {
            var (existingRule, _) = await SeedingRuleHelper.FindByIdAsync(_dataContext, id);

            if (existingRule is null)
            {
                return this.ProblemResult(StatusCodes.Status404NotFound, $"Seeding rule with ID {id} not found");
            }

            RemoveRuleFromDbSet(existingRule);
            await _dataContext.SaveChangesAsync();

            _logger.LogInformation("Deleted seeding rule: {RuleName} with ID: {RuleId}", existingRule.Name, id);

            return NoContent();
        }
        finally
        {
            DataContext.Lock.Release();
        }
    }

    private static List<string> SanitizeStringList(List<string> list)
        => list.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();

    private static ISeedingRule CreateRule(DownloadClientTypeName typeName, Guid clientId, SeedingRuleRequest dto, int priority)
    {
        var categories = SanitizeStringList(dto.Categories);
        var trackerPatterns = SanitizeStringList(dto.TrackerPatterns);
        var tagsAny = SanitizeStringList(dto.TagsAny);
        var tagsAll = SanitizeStringList(dto.TagsAll);

        return typeName switch
        {
            DownloadClientTypeName.qBittorrent => new QBitSeedingRule
            {
                DownloadClientConfigId = clientId,
                Name = dto.Name.Trim(),
                Categories = categories,
                TrackerPatterns = trackerPatterns,
                TagsAny = tagsAny,
                TagsAll = tagsAll,
                Priority = priority,
                PrivacyType = dto.PrivacyType,
                MaxRatio = dto.MaxRatio,
                MinSeedTime = dto.MinSeedTime,
                MaxSeedTime = dto.MaxSeedTime,
                MinSeeders = dto.MinSeeders,
                MaxInactiveDays = dto.MaxInactiveDays,
                DeleteSourceFiles = dto.DeleteSourceFiles,
                Action = dto.Action,
            },
            DownloadClientTypeName.Deluge => new DelugeSeedingRule
            {
                DownloadClientConfigId = clientId,
                Name = dto.Name.Trim(),
                Categories = categories,
                TrackerPatterns = trackerPatterns,
                Priority = priority,
                PrivacyType = dto.PrivacyType,
                MaxRatio = dto.MaxRatio,
                MinSeedTime = dto.MinSeedTime,
                MaxSeedTime = dto.MaxSeedTime,
                MinSeeders = dto.MinSeeders,
                DeleteSourceFiles = dto.DeleteSourceFiles,
                Action = dto.Action,
            },
            DownloadClientTypeName.Transmission => new TransmissionSeedingRule
            {
                DownloadClientConfigId = clientId,
                Name = dto.Name.Trim(),
                Categories = categories,
                TrackerPatterns = trackerPatterns,
                TagsAny = tagsAny,
                TagsAll = tagsAll,
                Priority = priority,
                PrivacyType = dto.PrivacyType,
                MaxRatio = dto.MaxRatio,
                MinSeedTime = dto.MinSeedTime,
                MaxSeedTime = dto.MaxSeedTime,
                MinSeeders = dto.MinSeeders,
                DeleteSourceFiles = dto.DeleteSourceFiles,
                Action = dto.Action,
            },
            DownloadClientTypeName.uTorrent => new UTorrentSeedingRule
            {
                DownloadClientConfigId = clientId,
                Name = dto.Name.Trim(),
                Categories = categories,
                TrackerPatterns = trackerPatterns,
                Priority = priority,
                PrivacyType = dto.PrivacyType,
                MaxRatio = dto.MaxRatio,
                MinSeedTime = dto.MinSeedTime,
                MaxSeedTime = dto.MaxSeedTime,
                MinSeeders = dto.MinSeeders,
                DeleteSourceFiles = dto.DeleteSourceFiles,
                Action = dto.Action,
            },
            DownloadClientTypeName.rTorrent => new RTorrentSeedingRule
            {
                DownloadClientConfigId = clientId,
                Name = dto.Name.Trim(),
                Categories = categories,
                TrackerPatterns = trackerPatterns,
                Priority = priority,
                PrivacyType = dto.PrivacyType,
                MaxRatio = dto.MaxRatio,
                MinSeedTime = dto.MinSeedTime,
                MaxSeedTime = dto.MaxSeedTime,
                DeleteSourceFiles = dto.DeleteSourceFiles,
                Action = dto.Action,
            },
            DownloadClientTypeName.Amule => new AmuleSeedingRule
            {
                DownloadClientConfigId = clientId,
                Name = dto.Name.Trim(),
                Categories = categories,
                TrackerPatterns = trackerPatterns,
                Priority = priority,
                PrivacyType = dto.PrivacyType,
                MaxRatio = dto.MaxRatio,
                MinSeedTime = dto.MinSeedTime,
                MaxSeedTime = dto.MaxSeedTime,
                DeleteSourceFiles = dto.DeleteSourceFiles,
                Action = dto.Action,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(typeName), typeName, "Unsupported download client type")
        };
    }

    private void AddRuleToDbSet(ISeedingRule rule)
    {
        switch (rule)
        {
            case QBitSeedingRule qbit:
                _dataContext.QBitSeedingRules.Add(qbit);
                break;
            case DelugeSeedingRule deluge:
                _dataContext.DelugeSeedingRules.Add(deluge);
                break;
            case TransmissionSeedingRule transmission:
                _dataContext.TransmissionSeedingRules.Add(transmission);
                break;
            case UTorrentSeedingRule utorrent:
                _dataContext.UTorrentSeedingRules.Add(utorrent);
                break;
            case RTorrentSeedingRule rtorrent:
                _dataContext.RTorrentSeedingRules.Add(rtorrent);
                break;
            case AmuleSeedingRule amule:
                _dataContext.AmuleSeedingRules.Add(amule);
                break;
        }
    }

    private void RemoveRuleFromDbSet(ISeedingRule rule)
    {
        switch (rule)
        {
            case QBitSeedingRule qbit:
                _dataContext.QBitSeedingRules.Remove(qbit);
                break;
            case DelugeSeedingRule deluge:
                _dataContext.DelugeSeedingRules.Remove(deluge);
                break;
            case TransmissionSeedingRule transmission:
                _dataContext.TransmissionSeedingRules.Remove(transmission);
                break;
            case UTorrentSeedingRule utorrent:
                _dataContext.UTorrentSeedingRules.Remove(utorrent);
                break;
            case RTorrentSeedingRule rtorrent:
                _dataContext.RTorrentSeedingRules.Remove(rtorrent);
                break;
            case AmuleSeedingRule amule:
                _dataContext.AmuleSeedingRules.Remove(amule);
                break;
        }
    }
}
