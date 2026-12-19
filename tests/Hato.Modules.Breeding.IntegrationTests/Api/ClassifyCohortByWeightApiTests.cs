using System.Net.Http.Json;
using Hato.Modules.Breeding.Contracts;
using Hato.Modules.Breeding.Infrastructure.Persistence;
using Hato.Modules.Livestock.Domain;
using Hato.Modules.Livestock.Infrastructure.Persistence;
using Hato.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hato.Modules.Breeding.IntegrationTests.Api;

/// <summary>
/// ADR-0023: classifying a weaned cohort leaves one event per animal, one per destination
/// lot and the memberships. The endpoint used to answer 200 and mark the cohort as sorted
/// while the Livestock side was never saved, so the animals never reached their lot.
/// </summary>
public class ClassifyCohortByWeightApiTests(BreedingApiFactory factory) : IClassFixture<BreedingApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Classify_PersistsEventsAndMemberships_AndMarksTheCohort()
    {
        var (cohortId, animalIds) = await CreateWeanedCohortAsync(headCount: 3);
        var lotId = await CreateHeadcountLotAsync();

        var response = await ClassifyAsync(cohortId, animalIds, lotId);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        using var scope = factory.Services.CreateScope();
        var livestock = scope.ServiceProvider.GetRequiredService<LivestockDbContext>();
        var sorted = await livestock.AnimalEvents.AsNoTracking()
            .Where(e => e.EventType == EventType.WeightSorted && animalIds.Contains(e.AnimalId!.Value))
            .ToListAsync();
        var lotEvent = await livestock.AnimalEvents.AsNoTracking()
            .SingleAsync(e => e.EventType == EventType.GroupWeightSorting && e.GroupId == lotId);
        var members = await livestock.GroupMemberships.AsNoTracking()
            .Where(m => m.GroupId == lotId).Select(m => m.AnimalId).ToListAsync();

        Assert.Equal(animalIds.Order(), sorted.Select(e => e.AnimalId!.Value).Order());
        Assert.Equal(3, lotEvent.AffectedCount);
        Assert.Equal(animalIds.Order(), members.Order());
        Assert.All(sorted.Append(lotEvent), e => Assert.Equal(TestAuthHandler.AdminFullName, e.RecordedByLabel));

        var breeding = scope.ServiceProvider.GetRequiredService<BreedingDbContext>();
        var cohort = await breeding.NursingCohorts.AsNoTracking().SingleAsync(c => c.Id == cohortId);
        Assert.NotNull(cohort.SortedAt);
    }

    [Fact]
    public async Task Classify_WithUnknownLot_ChangesNothing()
    {
        var (cohortId, animalIds) = await CreateWeanedCohortAsync(headCount: 2);

        var response = await ClassifyAsync(cohortId, animalIds, Guid.NewGuid());
        Assert.False(response.IsSuccessStatusCode);

        using var scope = factory.Services.CreateScope();
        var livestock = scope.ServiceProvider.GetRequiredService<LivestockDbContext>();
        Assert.False(await livestock.AnimalEvents.AnyAsync(
            e => e.EventType == EventType.WeightSorted && animalIds.Contains(e.AnimalId!.Value)));
        var breeding = scope.ServiceProvider.GetRequiredService<BreedingDbContext>();
        Assert.Null((await breeding.NursingCohorts.AsNoTracking().SingleAsync(c => c.Id == cohortId)).SortedAt);
    }

    [Fact]
    public async Task Classify_BeforeTheCohortStarted_LeavesNoEvents()
    {
        var (cohortId, animalIds) = await CreateWeanedCohortAsync(headCount: 2);
        var lotId = await CreateHeadcountLotAsync();

        var response = await ClassifyAsync(cohortId, animalIds, lotId, sortingDate: new DateOnly(2026, 7, 1));
        Assert.False(response.IsSuccessStatusCode);

        using var scope = factory.Services.CreateScope();
        var livestock = scope.ServiceProvider.GetRequiredService<LivestockDbContext>();
        Assert.False(await livestock.AnimalEvents.AnyAsync(e => e.GroupId == lotId));
        Assert.False(await livestock.GroupMemberships.AnyAsync(m => m.GroupId == lotId));
    }

    private Task<HttpResponseMessage> ClassifyAsync(
        Guid cohortId, List<Guid> animalIds, Guid lotId, DateOnly? sortingDate = null) =>
        _client.PostAsJsonAsync($"/api/v1/breeding/cohorts/{cohortId}/classify-by-weight", new
        {
            sortingDate = sortingDate ?? new DateOnly(2026, 8, 26),
            assignments = animalIds.Select((animalId, i) => new { animalId, targetGroupId = lotId, weightKg = 6.5m + i }),
        });

    private async Task<(Guid CohortId, List<Guid> AnimalIds)> CreateWeanedCohortAsync(int headCount)
    {
        var speciesId = await PostForIdAsync("/api/v1/species", new { name = $"Porcino-{Guid.NewGuid():N}" });
        using (var scope = factory.Services.CreateScope())
        {
            var livestock = scope.ServiceProvider.GetRequiredService<LivestockDbContext>();
            (await livestock.Species.SingleAsync(s => s.Id == speciesId)).UpdateLactation(24, cohortWindowDays: null);
            await livestock.SaveChangesAsync();
        }

        var damId = await PostForIdAsync("/api/v1/animals", new { speciesId, sex = "Female" });
        var response = await _client.PostAsJsonAsync("/api/v1/breeding/birthings", new
        {
            damId,
            birthDate = new DateOnly(2026, 8, 1),
            difficulty = "Normal",
            bornAlive = headCount,
            offspring = Enumerable.Range(0, headCount)
                .Select(i => new { childId = Guid.NewGuid(), farmTag = $"L-{Guid.NewGuid():N}"[..12], sex = "F" }),
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var birthing = (await response.Content.ReadFromJsonAsync<BirthingDto>())!;
        var cohortId = birthing.NursingCohortId!.Value;

        using (var scope = factory.Services.CreateScope())
        {
            var breeding = scope.ServiceProvider.GetRequiredService<BreedingDbContext>();
            (await breeding.Birthings.SingleAsync(b => b.Id == birthing.Id)).RecordWeaning(new DateOnly(2026, 8, 25), headCount);
            (await breeding.NursingCohorts.SingleAsync(c => c.Id == cohortId)).RecordWeaning(new DateOnly(2026, 8, 25), headCount);
            await breeding.SaveChangesAsync();

            var livestock = scope.ServiceProvider.GetRequiredService<LivestockDbContext>();
            return (cohortId, await livestock.Animals.Where(a => a.BirthingId == birthing.Id).Select(a => a.Id).ToListAsync());
        }
    }

    private Task<Guid> CreateHeadcountLotAsync() => PostForIdAsync("/api/v1/animal-groups", new
    {
        name = $"Engorde-{Guid.NewGuid():N}",
        trackingMode = "Headcount",
    });

    private async Task<Guid> PostForIdAsync(string url, object payload)
    {
        var response = await _client.PostAsJsonAsync(url, payload);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CreatedId>())!.Id;
    }

    private sealed record CreatedId(Guid Id);
}
