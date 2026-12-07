namespace HookRelay.Core.Exceptions;

public class ConcurrencyException : BusinessException
{
    public ConcurrencyException(string message) : base(message) { }
    public ConcurrencyException(string message, Exception innerException) : base(message, innerException) { }
}
