using Hato.Modules.Breeding.Application.Abstractions;
using Hato.Modules.Breeding.Infrastructure.Persistence;
using Hato.Modules.Livestock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hato.Api;

internal sealed class CohortClassificationTransaction(
    BreedingDbContext breeding,
    LivestockDbContext livestock) : ICohortClassificationTransaction
{
    public async Task<TResult> ExecuteAsync<TResult>(Func<Task<TResult>> classify, CancellationToken cancellationToken)
    {
        var livestockConnectionString = livestock.Database.GetConnectionString();

        // Both contexts target HatoDb. Sharing the physical connection keeps this a local transaction.
        livestock.Database.SetDbConnection(breeding.Database.GetDbConnection());
        try
        {
            await using var transaction = await breeding.Database.BeginTransactionAsync(cancellationToken);
            TResult result;
            await using (await livestock.Database.UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken))
            {
                result = await classify();
            }

            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        finally
        {
            livestock.Database.SetDbConnection(null);
            livestock.Database.SetConnectionString(livestockConnectionString);
        }
    }
}
