namespace Cleanuparr.Domain.Helpers;

/// <summary>
/// Reads floating point values that clients send.
/// </summary>
public static class FiniteNumber
{
    /// <summary>
    /// Returns the value when it is finite, otherwise 0.
    /// </summary>
    /// <param name="value">Value from the client.</param>
    /// <returns>The value, or 0 when it is NaN or infinity.</returns>
    public static double OrZero(double value)
    {
        return double.IsFinite(value) ? value : 0.0;
    }
}
