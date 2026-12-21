using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hato.Modules.People.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Seeds <c>livestock.treatments.configure</c> and grants it to admin and veterinarian
    /// (issue #91). Replaces <c>20260807210443_AddLivestockTreatmentsConfigurePermission</c>,
    /// which was merged without its <c>.Designer.cs</c>: EF Core never discovered it, so the
    /// permission never reached any database and veterinarians got a 403.
    /// <c>ON CONFLICT</c> covers an installation where someone inserted the row by hand.
    /// </summary>
    public partial class SeedLivestockTreatmentsConfigure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO people.permissions (id, code, name, module, description, created_at)
                VALUES ('b6666666-6666-6666-6666-666666666666', 'livestock.treatments.configure',
                        'Configurar Catálogos de Tratamientos', 'Livestock',
                        'Permite crear y desactivar vías de administración y motivos de tratamiento', now())
                ON CONFLICT DO NOTHING;

                INSERT INTO people.role_permissions (role_id, permission_id)
                SELECT r.id, p.id
                FROM people.roles r
                CROSS JOIN people.permissions p
                WHERE r.code IN ('admin', 'veterinarian')
                  AND p.code = 'livestock.treatments.configure'
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM people.role_permissions
                WHERE permission_id IN (SELECT id FROM people.permissions WHERE code = 'livestock.treatments.configure');
                DELETE FROM people.permissions WHERE code = 'livestock.treatments.configure';
                """);
        }
    }
}
