using HookRelay.Core.Exceptions;
using HookRelay.Core.Interfaces.Repositories;
using Microsoft.EntityFrameworkCore;

namespace HookRelay.Infrastructure.Data;

public class UnitOfWork(AppDbContext db) : IUnitOfWork
{
    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyException("The record was modified by another process. Reload and retry.", ex);
        }
    }
}
