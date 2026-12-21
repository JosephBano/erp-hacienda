using System.Net;
using System.Net.Http.Json;
using Hato.Modules.Livestock.Application.AnimalGroups;
using Hato.Modules.Livestock.Domain;
using Hato.SharedKernel;
using Hato.TestSupport;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Hato.Modules.Livestock.IntegrationTests.Api;

public class AnimalGroupApiTests(HatoApiFactory factory) : IClassFixture<HatoApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task CreateGroup_AddMember_AndRemoveMember_RoundTripsThroughPostgres()
    {
        // 1. Create Species and Animal
        var speciesResponse = await _client.PostAsJsonAsync("/api/v1/species", new { name = $"Bovino-{Guid.NewGuid():N}", gestationDays = 283 });
        var speciesId = (await speciesResponse.Content.ReadFromJsonAsync<CreatedId>())!.Id;

        var animalResponse = await _client.PostAsJsonAsync("/api/v1/animals", new
        {
            speciesId,
            sex = Sex.Female,
            birthDate = (DateOnly?)null,
            breedId = (Guid?)null,
            categoryId = (Guid?)null,
        });
        var animalId = (await animalResponse.Content.ReadFromJsonAsync<CreatedId>())!.Id;

        // 2. Create Group
        var groupResponse = await _client.PostAsJsonAsync("/api/v1/animal-groups", new
        {
            name = "Vacas Lecheras - Ordeño 1",
            description = "Lote principal de ordeño matutino",
            speciesId = (Guid?)speciesId
        });
        groupResponse.EnsureSuccessStatusCode();
        var groupId = (await groupResponse.Content.ReadFromJsonAsync<CreatedId>())!.Id;

        // 3. Add Member to Group
        var addMemberResponse = await _client.PostAsJsonAsync($"/api/v1/animal-groups/{groupId}/members", new
        {
            animalId,
            joinedAt = new DateOnly(2026, 1, 15)
        });
        addMemberResponse.EnsureSuccessStatusCode();

        // 4. Fetch Group
        var getResponse = await _client.GetAsync($"/api/v1/animal-groups/{groupId}");
        getResponse.EnsureSuccessStatusCode();
        var group = await getResponse.Content.ReadFromJsonAsync<AnimalGroupDto>();

        Assert.NotNull(group);
        Assert.Equal("Vacas Lecheras - Ordeño 1", group!.Name);
        Assert.Single(group.Memberships);
        Assert.Equal(animalId, group.Memberships[0].AnimalId);
        Assert.True(group.Memberships[0].IsActive);

        // 5. Remove Member from Group
        var removeResponse = await _client.DeleteAsync($"/api/v1/animal-groups/{groupId}/members/{animalId}?leftAt=2026-07-01");
        removeResponse.EnsureSuccessStatusCode();

        // 6. Fetch Group again and check closed membership
        var getUpdatedResponse = await _client.GetAsync($"/api/v1/animal-groups/{groupId}");
        getUpdatedResponse.EnsureSuccessStatusCode();
        var updatedGroup = await getUpdatedResponse.Content.ReadFromJsonAsync<AnimalGroupDto>();

        Assert.NotNull(updatedGroup);
        Assert.Single(updatedGroup!.Memberships);
        Assert.False(updatedGroup.Memberships[0].IsActive);
        Assert.Equal(new DateOnly(2026, 7, 1), updatedGroup.Memberships[0].LeftAt);
    }

    [Fact]
    public async Task CreateGroup_WithEmptyName_ReturnsBadRequestProblemDetails()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/animal-groups", new
        {
            name = "",
            description = "Invalido"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // === ADR-0025 PR1: Update / Deactivate / Activate / ChangeTrackingMode handlers ===
    // Endpoint coverage arrives in PR2; the handler-level coverage lives here so PR1
    // is green on its own.

    [Fact]
    public async Task UpdateAnimalGroupCommand_UpdatesAllFields_AndResolvesSpeciesName()
    {
        var (groupId, originalSpeciesId) = await CreateGroupWithSpeciesAsync("Update Target");
        var newSpeciesId = await CreateSpeciesAsync($"Bovino-Update-{Guid.NewGuid():N}");

        var dto = await SendAsync(new UpdateAnimalGroupCommand(
            groupId,
            Name: "Update Target v2",
            Description: "Renombrado y reasignado",
            SpeciesId: newSpeciesId));

        Assert.Equal("Update Target v2", dto.Name);
        Assert.Equal("Renombrado y reasignado", dto.Description);
        Assert.Equal(newSpeciesId, dto.SpeciesId);
        Assert.NotNull(dto.SpeciesName);
        Assert.Equal(0, dto.LiveHeadCount); // no members, no disposals
    }

    [Fact]
    public async Task UpdateAnimalGroupCommand_OnNonexistentGroup_Throws()
    {
        var missing = Guid.NewGuid();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => SendAsync(new UpdateAnimalGroupCommand(
            missing, "Whatever", null, null)));
    }

    [Fact]
    public async Task UpdateAnimalGroupValidator_RejectsEmptyName()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Validator Target");

        var validator = new UpdateAnimalGroupValidator();
        var result = validator.Validate(new UpdateAnimalGroupCommand(groupId, "", null, null));
        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task DeactivateAnimalGroupCommand_FlipsIsActive_AndIsIdempotent()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Deactivate Target");

        await SendAsync(new DeactivateAnimalGroupCommand(groupId));
        var afterFirst = await GetByIdAsync(groupId);
        Assert.False(afterFirst.IsActive);

        await SendAsync(new DeactivateAnimalGroupCommand(groupId));
        var afterSecond = await GetByIdAsync(groupId);
        Assert.False(afterSecond.IsActive);
    }

    [Fact]
    public async Task ActivateAnimalGroupCommand_RestoresIsActive_FromFalse()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Activate Target");
        await SendAsync(new DeactivateAnimalGroupCommand(groupId));

        await SendAsync(new ActivateAnimalGroupCommand(groupId));

        var after = await GetByIdAsync(groupId);
        Assert.True(after.IsActive);
    }

    [Fact]
    public async Task ActivateAnimalGroupCommand_OnNonexistentGroup_Throws()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            SendAsync(new ActivateAnimalGroupCommand(Guid.NewGuid())));
    }

    [Fact]
    public async Task ChangeAnimalGroupTrackingModeCommand_OnEmptyGroup_Succeeds()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("ChangeMode Target");

        // Command returns Unit; the canonical state is observable via GetByIdAsync.
        await SendAsync(new ChangeAnimalGroupTrackingModeCommand(groupId, TrackingMode.Headcount));

        var after = await GetByIdAsync(groupId);
        Assert.Equal(TrackingMode.Headcount, after.TrackingMode);
        Assert.True(after.IsActive);
    }

    [Fact]
    public async Task ChangeAnimalGroupTrackingModeCommand_SameMode_IsNoOp()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("NoOp Target", TrackingMode.Headcount);

        // Same-mode is a no-op: command returns Unit, state remains unchanged.
        await SendAsync(new ChangeAnimalGroupTrackingModeCommand(groupId, TrackingMode.Headcount));

        var after = await GetByIdAsync(groupId);
        Assert.Equal(TrackingMode.Headcount, after.TrackingMode);
    }

    [Fact]
    public async Task ChangeAnimalGroupTrackingModeCommand_OnInactiveGroup_ThrowsDomainException()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Inactive ChangeMode Target");
        await SendAsync(new DeactivateAnimalGroupCommand(groupId));

        // Request a different mode so the handler actually attempts the change
        // (same-mode is a no-op and skips the IsActive guard by design).
        await Assert.ThrowsAsync<DomainException>(() =>
            SendAsync(new ChangeAnimalGroupTrackingModeCommand(groupId, TrackingMode.Headcount)));
    }

    [Fact]
    public async Task ChangeAnimalGroupTrackingModeCommand_OnGroupWithActiveMember_ThrowsStateException()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("WithMember ChangeMode Target");
        var animalId = await CreateAnimalAsync();

        await SendAsync(new AddGroupMemberCommand(groupId, animalId, new DateOnly(2026, 8, 1)));

        var ex = await Assert.ThrowsAsync<Hato.Modules.Livestock.Domain.Exceptions.AnimalGroupStateException>(() =>
            SendAsync(new ChangeAnimalGroupTrackingModeCommand(groupId, TrackingMode.Headcount)));

        Assert.Contains("miembros activos", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChangeAnimalGroupTrackingModeCommand_OnGroupWithEvent_ThrowsStateException()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("WithEvent ChangeMode Target");

        // Seed a group event directly via MediatR so the test exercises the handler
        // (RecordGroupEvent) the same way the API does, without coupling to the
        // HTTP request shape.
        await SendAsync(new Hato.Modules.Livestock.Application.Events.RecordGroupEventCommand(
            GroupId: groupId,
            EventType: EventType.GroupWeightSorting,
            OccurredAt: new DateTimeOffset(2026, 8, 1, 12, 0, 0, TimeSpan.Zero),
            RecordedBy: "test-suite",
            PayloadJson: "{\"head_count\":10,\"avg_kg\":30.0}"));

        var ex = await Assert.ThrowsAsync<Hato.Modules.Livestock.Domain.Exceptions.AnimalGroupStateException>(() =>
            SendAsync(new ChangeAnimalGroupTrackingModeCommand(groupId, TrackingMode.Headcount)));

        Assert.Contains("eventos registrados", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetAnimalGroupsQuery_PopulatesLiveHeadCountAndSpeciesName()
    {
        var speciesId = await CreateSpeciesAsync($"Bovino-List-{Guid.NewGuid():N}");
        var groupId = await CreateGroupOnlyAsync(speciesId: speciesId, name: "List Target");

        // Seed 1 active member, no disposals → LiveHeadCount should be 1.
        var animalId = await CreateAnimalAsync();
        await SendAsync(new AddGroupMemberCommand(groupId, animalId, new DateOnly(2026, 8, 1)));

        var groups = await SendAsync(new GetAnimalGroupsQuery(IncludeInactive: false));

        var found = groups.Single(g => g.Id == groupId);
        Assert.Equal(1, found.LiveHeadCount);
        Assert.NotNull(found.SpeciesName);
        Assert.Equal(speciesId, found.SpeciesId);
    }

    // === Helpers ===
    // Following the MortalityCauseApiTests.cs precedent: resolve ISender from a fresh
    // scope and dispatch directly. Two overloads: typed response (queries, commands
    // returning a value) and untyped (MediatR's IRequest marker for void-returning
    // commands like AddGroupMember / DeactivateAnimalGroup).

    private async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.SignInTestUser();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.Send(request);
    }

    private async Task SendAsync(IRequest request)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.SignInTestUser();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        await sender.Send(request);
    }

    private async Task<AnimalGroupDto> GetByIdAsync(Guid id)
    {
        return await SendAsync(new GetAnimalGroupByIdQuery(id));
    }

    private async Task<Guid> CreateSpeciesAsync(string? name = null)
    {
        var response = await _client.PostAsJsonAsync("/api/v1/species", new
        {
            name = name ?? $"Bovino-{Guid.NewGuid():N}",
            gestationDays = 283,
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatedId>())!.Id;
    }

    private async Task<Guid> CreateAnimalAsync()
    {
        var speciesId = await CreateSpeciesAsync();
        var response = await _client.PostAsJsonAsync("/api/v1/animals", new
        {
            speciesId,
            sex = Sex.Female,
            birthDate = (DateOnly?)null,
            breedId = (Guid?)null,
            categoryId = (Guid?)null,
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatedId>())!.Id;
    }

    private async Task<Guid> CreateGroupOnlyAsync(Guid? speciesId = null, string? name = null, TrackingMode mode = TrackingMode.Individual)
    {
        var response = await _client.PostAsJsonAsync("/api/v1/animal-groups", new
        {
            name = name ?? $"Group-{Guid.NewGuid():N}",
            description = (string?)null,
            speciesId = speciesId,
            trackingMode = mode,
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatedId>())!.Id;
    }

    private async Task<(Guid groupId, Guid speciesId)> CreateGroupWithSpeciesAsync(string name, TrackingMode mode = TrackingMode.Individual)
    {
        var speciesId = await CreateSpeciesAsync();
        var groupId = await CreateGroupOnlyAsync(speciesId, name, mode);
        return (groupId, speciesId);
    }

    private sealed record CreatedId(Guid Id);

    // === ADR-0025 PR2: HTTP endpoint coverage (PUT, DELETE, POST /activate, PATCH /tracking-mode) ===
    // Handler-level coverage lives above via ISender; here we assert the HTTP shape and the
    // permission policy that gates the endpoints. The 403-permission tests live in
    // AnimalGroupAuthApiTests because they need real JWT auth (TestAuthHandler is always
    // admin, which masks every RequirePermission gate).

    [Fact]
    public async Task PutGroup_UpdatesNameDescriptionSpecies_Returns204()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Put Target");
        var newSpeciesId = await CreateSpeciesAsync($"Bovino-Put-{Guid.NewGuid():N}");

        var response = await _client.PutAsJsonAsync($"/api/v1/animal-groups/{groupId}", new
        {
            name = "Put Target v2",
            description = "renombrado",
            speciesId = (Guid?)newSpeciesId,
        });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var after = await GetByIdAsync(groupId);
        Assert.Equal("Put Target v2", after.Name);
        Assert.Equal("renombrado", after.Description);
        Assert.Equal(newSpeciesId, after.SpeciesId);
    }

    [Fact]
    public async Task PutGroup_WithEmptyName_Returns400_ProblemDetails()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Put Empty Target");

        var response = await _client.PutAsJsonAsync($"/api/v1/animal-groups/{groupId}", new
        {
            name = "",
            description = "no name",
            speciesId = (Guid?)null,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task PutGroup_OnNonexistent_Returns404()
    {
        var response = await _client.PutAsJsonAsync($"/api/v1/animal-groups/{Guid.NewGuid()}", new
        {
            name = "Whatever",
            description = "x",
            speciesId = (Guid?)null,
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteGroup_DeactivatesGroup_Returns204()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Delete Target");

        var response = await _client.DeleteAsync($"/api/v1/animal-groups/{groupId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var after = await GetByIdAsync(groupId);
        Assert.False(after.IsActive);
    }

    [Fact]
    public async Task DeleteGroup_OnNonexistent_Returns404()
    {
        var response = await _client.DeleteAsync($"/api/v1/animal-groups/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteGroup_Twice_IsIdempotent()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Delete Idempotent Target");

        var first = await _client.DeleteAsync($"/api/v1/animal-groups/{groupId}");
        var second = await _client.DeleteAsync($"/api/v1/animal-groups/{groupId}");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
    }

    [Fact]
    public async Task PostActivate_AfterDeactivate_RestoresActive_Returns204()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Activate Target");
        await _client.DeleteAsync($"/api/v1/animal-groups/{groupId}");

        var response = await _client.PostAsync($"/api/v1/animal-groups/{groupId}/activate", content: null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var after = await GetByIdAsync(groupId);
        Assert.True(after.IsActive);
    }

    [Fact]
    public async Task PostActivate_OnNonexistent_Returns404()
    {
        var response = await _client.PostAsync($"/api/v1/animal-groups/{Guid.NewGuid()}/activate", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PostActivate_OnAlreadyActive_IsIdempotent()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Activate Idempotent Target");

        var response = await _client.PostAsync($"/api/v1/animal-groups/{groupId}/activate", content: null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task PatchTrackingMode_OnEmptyGroup_Returns204()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Patch Target");

        var response = await _client.PatchAsJsonAsync($"/api/v1/animal-groups/{groupId}/tracking-mode", new
        {
            trackingMode = "Headcount",
        });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var after = await GetByIdAsync(groupId);
        Assert.Equal(TrackingMode.Headcount, after.TrackingMode);
    }

    [Fact]
    public async Task PatchTrackingMode_OnGroupWithEvent_Returns409_ProblemDetails()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Patch Blocked Target");

        // Seed a group event so the guard fires.
        await SendAsync(new Hato.Modules.Livestock.Application.Events.RecordGroupEventCommand(
            GroupId: groupId,
            EventType: EventType.GroupWeightSorting,
            OccurredAt: new DateTimeOffset(2026, 8, 1, 12, 0, 0, TimeSpan.Zero),
            RecordedBy: "test-suite",
            PayloadJson: "{\"head_count\":10,\"avg_kg\":30.0}"));

        var response = await _client.PatchAsJsonAsync($"/api/v1/animal-groups/{groupId}/tracking-mode", new
        {
            trackingMode = "Headcount",
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("eventos registrados", problem!.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PatchTrackingMode_OnGroupWithMembership_Returns409_ProblemDetails()
    {
        // ADR-0025 T2.5: the sibling guard (group with events) is covered at HTTP level
        // above; this is the active-membership half of the same 409. Handler-level
        // coverage lives in ChangeAnimalGroupTrackingModeCommand_OnGroupWithActiveMember_
        // ThrowsStateException — this test pins that AnimalGroupStateException still
        // surfaces as 409 Conflict through the endpoint, not just as an exception.
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Patch Member Blocked");

        var animalId = await CreateAnimalAsync();
        await SendAsync(new AddGroupMemberCommand(groupId, animalId, new DateOnly(2026, 8, 1)));

        var response = await _client.PatchAsJsonAsync($"/api/v1/animal-groups/{groupId}/tracking-mode", new
        {
            trackingMode = "Headcount",
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("miembros activos", problem!.Detail, StringComparison.OrdinalIgnoreCase);

        // The rejected change must not have been persisted.
        var after = await GetByIdAsync(groupId);
        Assert.Equal(TrackingMode.Individual, after.TrackingMode);
    }

    [Fact]
    public async Task PatchTrackingMode_OnInactiveGroup_Returns400_ProblemDetails()
    {
        var (groupId, _) = await CreateGroupWithSpeciesAsync("Patch Inactive Target");
        await _client.DeleteAsync($"/api/v1/animal-groups/{groupId}");

        var response = await _client.PatchAsJsonAsync($"/api/v1/animal-groups/{groupId}/tracking-mode", new
        {
            trackingMode = "Headcount",
        });

        // DomainException from AnimalGroup.ChangeTrackingMode maps to 400.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Coexistence_IndividualAndHeadcountGroups_CanCoexistWithoutCrossContamination()
    {
        // 1. Create Species
        var speciesId = await CreateSpeciesAsync($"Bovino-Coexist-{Guid.NewGuid():N}");

        // 2. Create an Individual group and a Headcount group
        var indGroupId = await CreateGroupOnlyAsync(speciesId, "Lote Individual Coexist", TrackingMode.Individual);
        var hcGroupId = await CreateGroupOnlyAsync(speciesId, "Lote Conteo Coexist", TrackingMode.Headcount);

        // 3. Add an animal to the Individual group
        var animalId = await CreateAnimalAsync();
        await SendAsync(new AddGroupMemberCommand(indGroupId, animalId, new DateOnly(2026, 8, 1)));

        // 4. Record a group event on the Headcount group
        await SendAsync(new Hato.Modules.Livestock.Application.Events.RecordGroupEventCommand(
            GroupId: hcGroupId,
            EventType: EventType.GroupWeightSorting,
            OccurredAt: new DateTimeOffset(2026, 8, 1, 12, 0, 0, TimeSpan.Zero),
            RecordedBy: "test-suite",
            PayloadJson: "{\"head_count\":10,\"avg_kg\":30.0}"));

        // 5. Query both groups by id and verify isolation (no cross-contamination, T5.6)
        var indGroup = await GetByIdAsync(indGroupId);
        var hcGroup = await GetByIdAsync(hcGroupId);

        Assert.Equal(TrackingMode.Individual, indGroup.TrackingMode);
        Assert.Equal(1, indGroup.LiveHeadCount);
        Assert.Single(indGroup.Memberships);
        Assert.Equal(animalId, indGroup.Memberships[0].AnimalId);

        Assert.Equal(TrackingMode.Headcount, hcGroup.TrackingMode);
        Assert.Empty(hcGroup.Memberships);

        // 6. Update individual group (T5.7: UpdateAnimalGroupCommand does not receive TrackingMode)
        var updated = await SendAsync(new UpdateAnimalGroupCommand(
            indGroupId,
            "Lote Individual Renombrado",
            "Sin alterar modo",
            speciesId));
        Assert.Equal(TrackingMode.Individual, updated.TrackingMode);

        // 7. Verify listing returns both groups with their respective TrackingMode intact
        var allGroups = await SendAsync(new GetAnimalGroupsQuery(IncludeInactive: false));
        var indInList = allGroups.Single(g => g.Id == indGroupId);
        var hcInList = allGroups.Single(g => g.Id == hcGroupId);

        Assert.Equal(TrackingMode.Individual, indInList.TrackingMode);
        Assert.Equal(TrackingMode.Headcount, hcInList.TrackingMode);
    }
}
