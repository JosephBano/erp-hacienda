using System.Net;
using System.Net.Http.Json;
using Hato.Modules.Breeding.Contracts;
using Hato.Modules.Breeding.Infrastructure.Persistence;
using Hato.Modules.Livestock.Domain;
using Hato.Modules.Livestock.Infrastructure.Persistence;
using Hato.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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

    [Fact]
    public async Task Classify_WithOffspringFromAnotherCohort_RejectsAllAssignments()
    {
        var (cohortId, animalIds) = await CreateWeanedCohortAsync(headCount: 2);
        var (_, otherAnimalIds) = await CreateWeanedCohortAsync(headCount: 1);
        var lotId = await CreateHeadcountLotAsync();
        List<Guid> assignments = [animalIds[0], otherAnimalIds.Single()];

        using var response = await ClassifyAsync(cohortId, assignments, lotId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(otherAnimalIds.Single().ToString(), await response.Content.ReadAsStringAsync());
        await AssertClassificationAsync(cohortId, assignments, lotId, saved: false);
    }

    [Fact]
    public async Task Classify_ConcurrentRequests_PersistOneClassification()
    {
        var (cohortId, animalIds) = await CreateWeanedCohortAsync(headCount: 2);
        var lotId = await CreateHeadcountLotAsync();
        var bothSaving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveAttempts = 0;
        // Hold both requests after the Livestock writes and before either updates the cohort.
        using var interceptedFactory = WithBreedingSaveInterceptor(async cancellationToken =>
        {
            if (Interlocked.Increment(ref saveAttempts) == 2)
                bothSaving.SetResult();

            await bothSaving.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        });
        using var client = interceptedFactory.CreateClient();

        var responses = await Task.WhenAll(
            ClassifyAsync(cohortId, animalIds, lotId, client: client),
            ClassifyAsync(cohortId, animalIds, lotId, client: client));

        using var first = responses[0];
        using var second = responses[1];
        Assert.Equal(1, responses.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(HttpStatusCode.BadRequest, responses.Single(r => !r.IsSuccessStatusCode).StatusCode);
        await AssertClassificationAsync(cohortId, animalIds, lotId, saved: true);
    }

    [Fact]
    public async Task Classify_AfterBreedingSaveFails_RetryPersistsOneClassification()
    {
        var (cohortId, animalIds) = await CreateWeanedCohortAsync(headCount: 2);
        var lotId = await CreateHeadcountLotAsync();
        const string saveError = "Fallo de guardado simulado en Breeding.";
        using var interceptedFactory = WithBreedingSaveInterceptor(_ => throw new InvalidOperationException(saveError));
        using var client = interceptedFactory.CreateClient();

        using var failed = await ClassifyAsync(cohortId, animalIds, lotId, client: client);

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Contains(saveError, await failed.Content.ReadAsStringAsync());
        await AssertClassificationAsync(cohortId, animalIds, lotId, saved: false);

        using var retried = await ClassifyAsync(cohortId, animalIds, lotId);

        Assert.True(retried.IsSuccessStatusCode, await retried.Content.ReadAsStringAsync());
        await AssertClassificationAsync(cohortId, animalIds, lotId, saved: true);
    }

    [Fact]
    public async Task Classify_WhenOneDiedAfterWeaning_TakesOnlyTheLiving()
    {
        var (cohortId, animalIds) = await CreateWeanedCohortAsync(headCount: 3);
        var lotId = await CreateHeadcountLotAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var livestock = scope.ServiceProvider.GetRequiredService<LivestockDbContext>();
            (await livestock.Animals.SingleAsync(a => a.Id == animalIds[0]))
                .Dispose(new DateTimeOffset(2026, 8, 26, 0, 0, 0, TimeSpan.Zero));
            await livestock.SaveChangesAsync();
        }

        using var withTheDead = await ClassifyAsync(cohortId, animalIds, lotId);
        Assert.Equal(HttpStatusCode.BadRequest, withTheDead.StatusCode);
        await AssertClassificationAsync(cohortId, animalIds, lotId, saved: false);

        var living = animalIds.Skip(1).ToList();
        using var response = await ClassifyAsync(cohortId, living, lotId);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        await AssertClassificationAsync(cohortId, living, lotId, saved: true);
    }

    [Fact]
    public async Task Classify_WhenOneIsAlreadyInTheLot_DoesNotCountItTwice()
    {
        var (cohortId, animalIds) = await CreateWeanedCohortAsync(headCount: 2);
        var lotId = await CreateHeadcountLotAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var livestock = scope.ServiceProvider.GetRequiredService<LivestockDbContext>();
            livestock.GroupMemberships.Add(GroupMembership.Create(animalIds[0], lotId, new DateOnly(2026, 8, 25)));
            await livestock.SaveChangesAsync();
        }

        using var response = await ClassifyAsync(cohortId, animalIds, lotId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var assertScope = factory.Services.CreateScope();
        var saved = assertScope.ServiceProvider.GetRequiredService<LivestockDbContext>();
        Assert.Equal(1, await saved.GroupMemberships.CountAsync(m => m.GroupId == lotId));
    }

    private async Task AssertClassificationAsync(
        Guid cohortId, List<Guid> animalIds, Guid lotId, bool saved)
    {
        using var scope = factory.Services.CreateScope();
        var livestock = scope.ServiceProvider.GetRequiredService<LivestockDbContext>();
        var sortedAnimalIds = await livestock.AnimalEvents
            .Where(e => e.EventType == EventType.WeightSorted && animalIds.Contains(e.AnimalId!.Value))
            .Select(e => e.AnimalId!.Value).ToListAsync();
        var members = await livestock.GroupMemberships
            .Where(m => m.GroupId == lotId).Select(m => m.AnimalId).ToListAsync();
        var groupEvents = await livestock.AnimalEvents.CountAsync(
            e => e.EventType == EventType.GroupWeightSorting && e.GroupId == lotId);

        var expectedAnimals = saved ? animalIds.Order().ToArray() : Array.Empty<Guid>();
        Assert.Equal(expectedAnimals, sortedAnimalIds.Order());
        Assert.Equal(expectedAnimals, members.Order());
        Assert.Equal(saved ? 1 : 0, groupEvents);

        var breeding = scope.ServiceProvider.GetRequiredService<BreedingDbContext>();
        var cohort = await breeding.NursingCohorts.AsNoTracking().SingleAsync(c => c.Id == cohortId);
        Assert.Equal(saved, cohort.SortedAt.HasValue);
    }

    private WebApplicationFactory<Program> WithBreedingSaveInterceptor(Func<CancellationToken, Task> onSave) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var originalOptions = services.Single(s => s.ServiceType == typeof(DbContextOptions<BreedingDbContext>));
            services.RemoveAll<DbContextOptions<BreedingDbContext>>();
            services.AddScoped(sp => new DbContextOptionsBuilder<BreedingDbContext>(
                    (DbContextOptions<BreedingDbContext>)originalOptions.ImplementationFactory!(sp))
                .AddInterceptors(new BreedingSaveInterceptor(onSave))
                .Options);
        }));

    private sealed class BreedingSaveInterceptor(Func<CancellationToken, Task> onSave) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await onSave(cancellationToken);
            return result;
        }
    }

    private Task<HttpResponseMessage> ClassifyAsync(
        Guid cohortId, List<Guid> animalIds, Guid lotId, DateOnly? sortingDate = null, HttpClient? client = null) =>
        (client ?? _client).PostAsJsonAsync($"/api/v1/breeding/cohorts/{cohortId}/classify-by-weight", new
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
