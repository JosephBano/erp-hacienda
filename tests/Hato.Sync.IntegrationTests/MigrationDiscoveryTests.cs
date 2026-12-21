using Hato.Modules.Breeding.Infrastructure.Persistence;
using Hato.Modules.Inventory.Infrastructure.Persistence;
using Hato.Modules.Livestock.Infrastructure.Persistence;
using Hato.Modules.People.Infrastructure.Persistence;
using Hato.Modules.Production.Infrastructure.Persistence;
using Hato.Modules.Tasks.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Hato.Sync.IntegrationTests;

/// <summary>
/// EF Core silently skips a migration class without <c>[Migration]</c>, which is what a
/// missing <c>.Designer.cs</c> leaves behind. It happened twice (issue #91), so it is
/// checked for every module instead of one migration at a time.
/// </summary>
public class MigrationDiscoveryTests
{
    [Theory]
    [InlineData(typeof(BreedingDbContext))]
    [InlineData(typeof(InventoryDbContext))]
    [InlineData(typeof(LivestockDbContext))]
    [InlineData(typeof(PeopleDbContext))]
    [InlineData(typeof(ProductionDbContext))]
    [InlineData(typeof(TasksDbContext))]
    public void EveryMigration_IsDiscoverableByEfCore(Type dbContextType)
    {
        var migrations = dbContextType.Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(Migration)) && !type.IsAbstract)
            .ToList();

        Assert.NotEmpty(migrations);
        Assert.Empty(migrations
            .Where(type => !Attribute.IsDefined(type, typeof(MigrationAttribute)))
            .Select(type => type.Name));
    }
}
