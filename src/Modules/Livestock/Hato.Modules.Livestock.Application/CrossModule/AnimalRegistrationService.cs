using Hato.Modules.Livestock.Application.Abstractions;
using Hato.Modules.Livestock.Contracts;
using Hato.Modules.Livestock.Domain;
using Hato.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace Hato.Modules.Livestock.Application.CrossModule;

/// <summary>
/// Implements Breeding's <see cref="IAnimalRegistrationService"/> contract: a newborn
/// inherits species/breed from its dam and is enrolled as a first-class Animal with
/// genealogy set, so "the calf was born inside the system" (Fase 2 exit criterion) holds.
/// </summary>
public class AnimalRegistrationService(ILivestockDbContext dbContext, ICurrentUser currentUser) : IAnimalRegistrationService
{
    public async Task<Guid> RegisterOffspringAsync(RegisterOffspringRequest request, CancellationToken cancellationToken)
    {
        var dam = await dbContext.Animals.FirstOrDefaultAsync(a => a.Id == request.DamId, cancellationToken)
            ?? throw new DomainException($"La madre con ID '{request.DamId}' no existe en Livestock.");

        var sex = ParseSex(request.Sex);

        var offspring = Animal.Register(
            dam.SpeciesId,
            sex,
            request.BirthDate,
            dam.BreedId,
            request.CategoryId,
            request.BirthWeightKg,
            id: request.ChildId);

        offspring.SetGenealogy(request.DamId, request.FatherAnimalId, request.FatherStrawId, request.BirthingId);

        if (!string.IsNullOrWhiteSpace(request.FarmTag))
            offspring.AssignIdentifier(IdentifierType.FarmTag, request.FarmTag, request.BirthDate);

        dbContext.Animals.Add(offspring);

        if (request.BirthWeightKg.HasValue && request.BirthWeightKg.Value > 0)
        {
            var author = RecordAuthor.From(currentUser);
            var weighingPayload = System.Text.Json.JsonSerializer.Serialize(new { weightKg = request.BirthWeightKg.Value });
            var weighingEvent = AnimalEvent.Create(
                offspring.Id,
                EventType.Weighing,
                request.BirthDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                author.Label,
                weighingPayload,
                recordedById: author.UserId);
            dbContext.AnimalEvents.Add(weighingEvent);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return offspring.Id;
    }

    public async Task<DamFitnessDto?> GetDamFitnessAsync(Guid damId, CancellationToken cancellationToken)
    {
        return await dbContext.Animals
            .AsNoTracking()
            .Where(a => a.Id == damId && a.DeletedAt == null)
            .Select(a => new DamFitnessDto(a.Id, a.Sex == Sex.Female, a.DisposedAt, a.SpeciesId))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Guid?> GetSpeciesAsync(Guid animalId, CancellationToken cancellationToken)
    {
        return await dbContext.Animals
            .AsNoTracking()
            .Where(a => a.Id == animalId && a.DeletedAt == null)
            .Select(a => (Guid?)a.SpeciesId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<int> CountPreweaningDeathsAsync(Guid birthingId, CancellationToken cancellationToken)
    {
        var offspringIds = await dbContext.Animals
            .AsNoTracking()
            .Where(a => a.BirthingId == birthingId && a.DeletedAt == null)
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);

        if (offspringIds.Count == 0)
        {
            return 0;
        }

        return await dbContext.AnimalEvents
            .AsNoTracking()
            .CountAsync(e => e.EventType == EventType.Disposal
                          && e.AnimalId.HasValue
                          && offspringIds.Contains(e.AnimalId.Value),
                      cancellationToken);
    }

    private static Sex ParseSex(string sex) => sex.Trim().ToUpperInvariant() switch
    {
        "M" or "MALE" or "MACHO" => Sex.Male,
        "F" or "FEMALE" or "HEMBRA" => Sex.Female,
        _ => Enum.Parse<Sex>(sex, ignoreCase: true),
    };
}
