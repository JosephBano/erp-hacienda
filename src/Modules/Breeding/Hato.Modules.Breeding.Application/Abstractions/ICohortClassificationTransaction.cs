namespace Hato.Modules.Breeding.Application.Abstractions;

/// <summary>Commits the Livestock and Breeding writes of a classification together.</summary>
public interface ICohortClassificationTransaction
{
    Task<TResult> ExecuteAsync<TResult>(Func<Task<TResult>> classify, CancellationToken cancellationToken);
}
