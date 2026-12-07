namespace HookRelay.Core.Interfaces.Repositories;

public interface IUnitOfWork
{
    /// <exception cref="Exceptions.ConcurrencyException">A concurrency token no longer matched.</exception>
    Task SaveChangesAsync(CancellationToken ct = default);
}
