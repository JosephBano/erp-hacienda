using System.Net.Http.Json;
using System.Text.Json;
using Hato.Modules.Inventory.Application.Abstractions;
using Hato.Modules.Livestock.Application.Abstractions;
using Hato.Modules.Production.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hato.Sync.IntegrationTests;

/// <summary>
/// Issue #31 / ADR-0045: an authenticated user who names somebody else as the author gets
/// the record signed with their own identity, through REST and through the sync push.
/// Uses real users and real JWTs: the fake scheme cannot tell two people apart.
/// </summary>
[Collection(SyncCollection.Name)]
public class RecordAuthorSpoofingTests(SyncApiFactory factory)
{
    private const string VictimLabel = "Veterinaria Suplantada";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnimalEvent_IsSignedByTheSession(bool viaSync)
    {
        var (context, victimId, label) = await ArrangeAsync("author-animal");
        var animalId = await context.CreateAnimalAsync(await context.CreateSpeciesAsync("Bovino"));
        var payload = new
        {
            animalId,
            eventType = "Weighing",
            occurredAt = DateTimeOffset.UtcNow,
            recordedBy = VictimLabel,
            recordedById = victimId,
            payloadJson = "{\"weightKg\":180}",
        };

        var id = viaSync
            ? await PushAsync(context, "recordAnimalEvent", payload)
            : await PostAsync(context, $"/api/v1/animals/{animalId}/events", payload);

        await AssertEventAuthorAsync(id, context.UserId, label);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GroupEvent_IsSignedByTheSession(bool viaSync)
    {
        var (context, victimId, label) = await ArrangeAsync("author-group");
        var groupId = await context.CreateGroupAsync("Engorde", trackingMode: "Headcount");
        var payload = new
        {
            groupId,
            eventType = "Vaccination",
            occurredAt = DateTimeOffset.UtcNow,
            recordedBy = VictimLabel,
            recordedById = victimId,
            payloadJson = "{}",
        };

        var id = viaSync
            ? await PushAsync(context, "recordGroupEvent", payload)
            : await PostAsync(context, $"/api/v1/animal-groups/{groupId}/events", payload);

        await AssertEventAuthorAsync(id, context.UserId, label);
    }

    [Fact]
    public async Task Correction_IsSignedByTheSession()
    {
        var (context, _, label) = await ArrangeAsync("author-correction");
        var animalId = await context.CreateAnimalAsync(await context.CreateSpeciesAsync("Bovino"));
        var occurredAt = DateTimeOffset.UtcNow;
        var originalEventId = await PushAsync(context, "recordAnimalEvent", new
        {
            animalId,
            eventType = "Weighing",
            occurredAt,
            recordedBy = VictimLabel,
            payloadJson = "{\"weightKg\":180}",
        });

        // Same instant as the original: the field window is the calendar day.
        var result = await context.PushAsync(
            "recordCorrection",
            new { originalEventId, recordedBy = VictimLabel, reason = "peso mal digitado" },
            occurredAt: occurredAt);

        await AssertEventAuthorAsync(AcceptedId(result), context.UserId, label);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Milking_IsSignedByTheSession(bool viaSync)
    {
        var (context, _, label) = await ArrangeAsync("author-milking");
        var payload = new
        {
            date = DateOnly.FromDateTime(DateTime.UtcNow),
            shift = "Morning",
            recordedBy = VictimLabel,
            totalLiters = 12m,
        };

        var id = viaSync
            ? await PushAsync(context, "recordMilking", payload)
            : await PostAsync(context, "/api/v1/milking-sessions", payload);

        using var scope = factory.Services.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<IProductionDbContext>()
            .MilkingSessions.AsNoTracking().SingleAsync(s => s.Id == id);
        Assert.Equal(context.UserId, session.RecordedById);
        Assert.Equal(label, session.RecordedByLabel);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FeedConsumption_IsSignedByTheSession(bool viaSync)
    {
        var (context, _, label) = await ArrangeAsync("author-feed");
        var groupId = await context.CreateGroupAsync("Engorde", trackingMode: "Headcount");
        var inventoryItemId = await context.CreateInventoryItemAsync();
        await context.CreateInventoryBatchAsync(inventoryItemId, "L-AUTHOR", 100m);
        var payload = new
        {
            groupId,
            inventoryItemId,
            quantity = 10m,
            consumedAt = DateOnly.FromDateTime(DateTime.UtcNow),
            recordedBy = VictimLabel,
        };

        var id = viaSync
            ? await PushAsync(context, "recordFeedConsumption", payload)
            : await PostAsync(context, "/api/v1/inventory/feed-consumptions", payload);

        using var scope = factory.Services.CreateScope();
        var consumption = await scope.ServiceProvider.GetRequiredService<IInventoryDbContext>()
            .GroupFeedConsumptions.AsNoTracking().SingleAsync(c => c.Id == id);
        Assert.Equal(context.UserId, consumption.RecordedById);
        Assert.Equal(label, consumption.RecordedByLabel);
    }

    [Fact]
    public async Task Author_IsNotRequiredFromTheClient()
    {
        var (context, _, label) = await ArrangeAsync("author-omitted");
        var animalId = await context.CreateAnimalAsync(await context.CreateSpeciesAsync("Bovino"));

        var id = await PostAsync(context, $"/api/v1/animals/{animalId}/events", new
        {
            eventType = "Weighing",
            occurredAt = DateTimeOffset.UtcNow,
            payloadJson = "{\"weightKg\":180}",
        });

        await AssertEventAuthorAsync(id, context.UserId, label);
    }

    private async Task<(SyncTestContext Context, Guid VictimId, string Label)> ArrangeAsync(string scenario)
    {
        var victim = await SyncTestContext.CreateAsync(factory, $"{scenario}-victim");
        var context = await SyncTestContext.CreateAsync(factory, scenario);
        return (context, victim.UserId, $"Usuario {scenario}");
    }

    private async Task AssertEventAuthorAsync(Guid eventId, Guid userId, string label)
    {
        using var scope = factory.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<ILivestockDbContext>()
            .AnimalEvents.AsNoTracking().SingleAsync(e => e.Id == eventId);
        Assert.Equal(userId, row.RecordedById);
        Assert.Equal(label, row.RecordedByLabel);
    }

    private static async Task<Guid> PushAsync(SyncTestContext context, string operationType, object payload) =>
        AcceptedId(await context.PushAsync(operationType, payload));

    private static Guid AcceptedId(JsonElement result)
    {
        Assert.True(result.GetProperty("status").GetString() == "Accepted", result.GetRawText());
        return Guid.Parse(result.GetProperty("resultRef").GetString()!);
    }

    private static async Task<Guid> PostAsync(SyncTestContext context, string url, object payload)
    {
        var response = await context.Client.PostAsJsonAsync(url, payload);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("id").GetGuid();
    }
}
