using Hato.Modules.People.Domain;
using Hato.Modules.People.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hato.Modules.People.IntegrationTests;

/// <summary>
/// Issue #91: the permission that gates the treatment catalogues must exist in a database
/// built from migrations, granted to the two roles that manage them and to no one else.
/// </summary>
public class SeedLivestockTreatmentsConfigureMigrationTests(PeopleApiFactory factory) : IClassFixture<PeopleApiFactory>
{
    [Fact]
    public async Task Migration_GrantsPermission_OnlyToAdminAndVeterinarian()
    {
        _ = factory.CreateClient();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PeopleDbContext>();

        var roles = await db.RolePermissions
            .AsNoTracking()
            .Where(rp => rp.Permission.Code == SystemPermissions.LivestockTreatmentsConfigure)
            .Select(rp => rp.Role.Code)
            .OrderBy(code => code)
            .ToListAsync();

        Assert.Equal([SystemRoles.Admin, SystemRoles.Veterinarian], roles);
    }
}
