using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;

namespace Cleanuparr.Persistence.Models.Configuration.QueueCleaner;

public abstract record QueueRule : IConfig
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid Id { get; init; } = Guid.NewGuid();
    
    public Guid QueueCleanerConfigId { get; set; }
    
    public QueueCleanerConfig QueueCleanerConfig { get; set; } = null!;
    
    public required string Name { get; init; }
    
    public bool Enabled { get; init; } = true;
    
    public int MaxStrikes { get; init; } = 3;
    
    public TorrentPrivacyType PrivacyType { get; init; } = TorrentPrivacyType.Public;

    public QueueRuleContentType ContentType { get; init; } = QueueRuleContentType.All;

    public ushort MinCompletionPercentage { get; init; } = 0;

    public ushort MaxCompletionPercentage { get; init; } = 100;
    
    public bool DeletePrivateTorrentsFromClient { get; init; } = false;

    public bool ChangeCategory { get; init; } = false;

    public abstract bool MatchesTorrent(ITorrentItemWrapper torrent);
    
    public virtual void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new Cleanuparr.Domain.Exceptions.CustomValidationException("Rule name cannot be empty");
        }

        if (!Enum.IsDefined(ContentType))
        {
            throw new Cleanuparr.Domain.Exceptions.CustomValidationException("Invalid content type");
        }

        if (MaxStrikes < 3)
        {
            throw new Cleanuparr.Domain.Exceptions.CustomValidationException("Max strikes must be at least 3");
        }

        if (MinCompletionPercentage > 100)
        {
            throw new Cleanuparr.Domain.Exceptions.CustomValidationException("Minimum completion percentage must be between 0 and 100");
        }

        if (MaxCompletionPercentage == 0)
        {
            throw new Cleanuparr.Domain.Exceptions.CustomValidationException("Maximum completion percentage must be greater than 0");
        }

        if (MaxCompletionPercentage > 100)
        {
            throw new Cleanuparr.Domain.Exceptions.CustomValidationException("Maximum completion percentage must be between 1 and 100");
        }

        if (MaxCompletionPercentage < MinCompletionPercentage)
        {
            throw new Cleanuparr.Domain.Exceptions.CustomValidationException("Maximum completion percentage must be greater than or equal to the minimum completion percentage");
        }

        if (ChangeCategory && DeletePrivateTorrentsFromClient)
        {
            throw new Cleanuparr.Domain.Exceptions.CustomValidationException("Cannot enable both deletion and category changing");
        }
    }
    
    /// <summary>
    /// Checks whether the rule's content type scope matches the download's upgrade status.
    /// </summary>
    /// <param name="isUpgrade">
    /// True when every record has a file.
    /// False when none does.
    /// Null when the arr cannot tell: not upgrade-detection capable, missing content id, or a mixed download.
    /// </param>
    public bool MatchesContentType(bool? isUpgrade)
    {
        return ContentType switch
        {
            QueueRuleContentType.All => true,
            QueueRuleContentType.New => isUpgrade == false,
            QueueRuleContentType.Upgrade => isUpgrade == true,
            _ => true
        };
    }

    protected bool MatchesPrivacyType(bool isPrivate)
    {
        return PrivacyType switch
        {
            TorrentPrivacyType.Public => !isPrivate,
            TorrentPrivacyType.Private => isPrivate,
            TorrentPrivacyType.Both => true,
            _ => true
        };
    }
    
    protected bool MatchesCompletionPercentage(double completionPercentage)
    {
        if (!double.IsFinite(completionPercentage) || MaxCompletionPercentage < MinCompletionPercentage)
        {
            return false;
        }

        bool meetsLowerBound = MinCompletionPercentage == 0
            ? completionPercentage >= 0
            : completionPercentage > MinCompletionPercentage;

        bool meetsUpperBound = completionPercentage <= MaxCompletionPercentage;

        return meetsLowerBound && meetsUpperBound;
    }
}