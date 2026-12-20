namespace Cleanuparr.Infrastructure.Health;

/// <summary>
/// Event arguments for arr instance health changes
/// </summary>
public class ArrInstanceHealthChangedEventArgs : EventArgs
{
    /// <summary>
    /// Gets the instance ID
    /// </summary>
    public Guid InstanceId { get; }

    /// <summary>
    /// Gets the health status
    /// </summary>
    public ArrHealthStatus Status { get; }

    /// <summary>
    /// Gets a value indicating whether this is a transition to a healthy state
    /// </summary>
    public bool IsRecovered { get; }

    /// <summary>
    /// Gets a value indicating whether this is a transition to an unhealthy state
    /// </summary>
    public bool IsDegraded { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ArrInstanceHealthChangedEventArgs"/> class
    /// </summary>
    /// <param name="instanceId">The instance ID</param>
    /// <param name="status">The current health status</param>
    /// <param name="previousStatus">The previous health status, if any</param>
    public ArrInstanceHealthChangedEventArgs(Guid instanceId, ArrHealthStatus status, ArrHealthStatus? previousStatus)
    {
        InstanceId = instanceId;
        Status = status;

        if (previousStatus != null)
        {
            IsRecovered = !previousStatus.IsHealthy && status.IsHealthy;
            IsDegraded = previousStatus.IsHealthy && !status.IsHealthy;
        }
        else
        {
            IsRecovered = false;
            IsDegraded = !status.IsHealthy;
        }
    }
}
