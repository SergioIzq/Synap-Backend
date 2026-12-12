using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Synap.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// busqueda-global D2: buscar tareas sin distinguir mayúsculas ni acentos, también por un trozo
    /// de palabra. unaccent() no es IMMUTABLE y no puede ir en un índice, así que se envuelve en
    /// synap_search_text con el diccionario fijado; la consulta usa la misma expresión que el índice.
    /// </summary>
    public partial class AddTaskTitleSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS unaccent;");
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pg_trgm;");

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION public.synap_search_text(value text)
                RETURNS text
                LANGUAGE sql
                IMMUTABLE PARALLEL SAFE STRICT
                AS $$ SELECT public.unaccent('public.unaccent'::regdictionary, lower(value)) $$;
                """);

            migrationBuilder.Sql(
                "CREATE INDEX idx_tasks_title_search ON tasks USING GIN (public.synap_search_text(title) gin_trgm_ops);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS idx_tasks_title_search;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS public.synap_search_text(text);");
            // Las extensiones se quedan: inofensivas, y unaccent la usa la búsqueda de notas.
        }
    }
}
