namespace Cleanuparr.Domain.Exceptions;

public class AmuleClientException : Exception
{
    public AmuleClientException(string message) : base(message)
    {
    }

    public AmuleClientException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
