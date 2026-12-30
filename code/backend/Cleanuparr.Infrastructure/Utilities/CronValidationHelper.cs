using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Models;
using Cleanuparr.Shared.Helpers;
using Quartz;
using Quartz.Spi;

namespace Cleanuparr.Infrastructure.Utilities;

/// <summary>
/// Helper class for validating cron expressions including trigger interval limits
/// </summary>
public static class CronValidationHelper
{
    /// <summary>
    /// Validates a cron expression against the application's trigger limits
    /// </summary>
    /// <param name="cronExpression">The cron expression to validate</param>
    /// <exception cref="CustomValidationException">Thrown when the cron expression is invalid or violates trigger limits</exception>
    public static void ValidateCronExpression(string cronExpression, JobType? jobType = null)
    {
        if (string.IsNullOrWhiteSpace(cronExpression))
        {
            throw new CustomValidationException("Cron expression cannot be null or empty");
        }

        // First check if it's a valid cron expression
        if (!CronExpression.IsValidExpression(cronExpression))
        {
            throw new CustomValidationException($"Invalid cron expression: {cronExpression}");
        }

        // Validate the trigger timing limits
        try
        {
            (TimeSpan triggerValue, TimeSpan localClockValue) = GetTriggerIntervals(cronExpression);

            ValidateMaxTriggerInterval(cronExpression, triggerValue, localClockValue);

            if (jobType is JobType.Seeker && triggerValue < Constants.SeekerMinLimit)
            {
                throw new CustomValidationException($"{cronExpression} should have a fire time of minimum {Constants.SeekerMinLimit.TotalMinutes} minutes");
            }

            if (jobType is not JobType.MalwareBlocker && triggerValue < Constants.TriggerMinLimit)
            {
                throw new CustomValidationException($"{cronExpression} should have a fire time of minimum {Constants.TriggerMinLimit.TotalSeconds} seconds");
            }
        }
        catch (CustomValidationException)
        {
            // Re-throw validation exceptions as-is
            throw;
        }
        catch (Exception ex)
        {
            throw new CustomValidationException($"Error validating cron expression '{cronExpression}'", ex);
        }
    }

    /// <summary>
    /// Validates that the trigger interval stays within the maximum limit on either the elapsed or the local clock time.
    /// </summary>
    /// <param name="cronExpression">The cron expression being validated</param>
    /// <param name="elapsed">The elapsed time between the next two fire times</param>
    /// <param name="localClock">The local clock time between the next two fire times</param>
    /// <exception cref="CustomValidationException">Thrown when both intervals exceed the maximum limit</exception>
    public static void ValidateMaxTriggerInterval(string cronExpression, TimeSpan elapsed, TimeSpan localClock)
    {
        if (elapsed > Constants.TriggerMaxLimit && localClock > Constants.TriggerMaxLimit)
        {
            throw new CustomValidationException($"{cronExpression} should have a fire time of maximum {Constants.TriggerMaxLimit.TotalHours} hours");
        }
    }

    /// <summary>
    /// Computes the elapsed time and the local clock time between the next two fire times.
    /// </summary>
    /// <param name="cronExpression">The cron expression to evaluate</param>
    /// <returns>The elapsed and local clock intervals between the next two fire times</returns>
    /// <exception cref="CustomValidationException">Thrown when the cron expression yields fewer than two fire times</exception>
    public static (TimeSpan Elapsed, TimeSpan LocalClock) GetTriggerIntervals(string cronExpression)
    {
        IOperableTrigger triggerObj = (IOperableTrigger)TriggerBuilder.Create()
            .WithIdentity("ValidationTrigger")
            .StartNow()
            .WithCronSchedule(cronExpression, x => x.WithMisfireHandlingInstructionDoNothing())
            .Build();

        IReadOnlyList<DateTimeOffset> nextFireTimes = TriggerUtils.ComputeFireTimes(triggerObj, null, 2);

        if (nextFireTimes.Count < 2)
        {
            throw new CustomValidationException($"Could not compute fire times for cron expression: {cronExpression}");
        }

        TimeSpan elapsed = nextFireTimes[1] - nextFireTimes[0];
        DateTime firstLocal = TimeZoneInfo.ConvertTime(nextFireTimes[0], TimeZoneInfo.Local).DateTime;
        DateTime secondLocal = TimeZoneInfo.ConvertTime(nextFireTimes[1], TimeZoneInfo.Local).DateTime;

        return (elapsed, secondLocal - firstLocal);
    }
}