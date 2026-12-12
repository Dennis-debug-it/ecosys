using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Lines carry whether their journal is posted and whether it is a year-end closing entry, so the main reports total
    /// lines from one partial covering index without joining every line to its journal. Triggers keep the flag honest.
    /// </summary>
    public partial class JournalLinePostedFlag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_journal_lines_tenant_id_company_id_entry_date",
                table: "journal_lines");

            migrationBuilder.AddColumn<bool>(
                name: "is_closing",
                table: "journal_lines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_posted",
                table: "journal_lines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Existing lines take their journal's state. Lines of posted journals are otherwise immutable, so the guard is
            // lifted for the backfill only; row-level security is relaxed for the owner for the same statement.
            migrationBuilder.Sql("""
                ALTER TABLE journal_lines DISABLE TRIGGER trg_journal_lines_immutable;
                ALTER TABLE journal_lines NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE journal_entries NO FORCE ROW LEVEL SECURITY;
                UPDATE journal_lines l
                SET is_posted = (j.status = 'Posted'),
                    is_closing = (j.type = 'Closing' OR (j.type = 'Reversal' AND EXISTS (
                        SELECT 1 FROM journal_entries c WHERE c.id = j.reverses_journal_id AND c.type = 'Closing')))
                FROM journal_entries j
                WHERE j.id = l.journal_entry_id AND (j.status = 'Posted' OR j.type IN ('Closing', 'Reversal'));
                ALTER TABLE journal_entries FORCE ROW LEVEL SECURITY;
                ALTER TABLE journal_lines FORCE ROW LEVEL SECURITY;
                ALTER TABLE journal_lines ENABLE TRIGGER trg_journal_lines_immutable;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_posted_by_company_date",
                table: "journal_lines",
                columns: new[] { "tenant_id", "company_id", "entry_date" },
                filter: "is_posted")
                .Annotation("Npgsql:IndexInclude", new[] { "account_id", "journal_entry_id", "base_debit", "base_credit", "is_closing" });

            migrationBuilder.Sql("""
                -- A posted journal's lines stay immutable, except that is_posted may turn on, alone, once: posting saves the
                -- journal and its lines together, in whichever order.
                CREATE OR REPLACE FUNCTION finance_forbid_posted_line_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    parent_status text;
                    parent_number text;
                BEGIN
                    SELECT status, number INTO parent_status, parent_number
                    FROM journal_entries WHERE id = OLD.journal_entry_id;
                    IF parent_status = 'Posted' THEN
                        IF TG_OP = 'UPDATE' AND NOT OLD.is_posted AND NEW.is_posted
                           AND (to_jsonb(NEW) - 'is_posted') = (to_jsonb(OLD) - 'is_posted') THEN
                            RETURN NEW;
                        END IF;
                        RAISE EXCEPTION 'Lines of posted journal % cannot be changed or deleted. Reverse it instead.', parent_number;
                    END IF;
                    IF TG_OP = 'DELETE' THEN
                        RETURN OLD;
                    END IF;
                    RETURN NEW;
                END $$;

                -- At commit, every line's is_posted matches its journal's status, so totals read from lines alone are right.
                CREATE FUNCTION finance_check_line_posted_flag() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    parent_status text;
                    parent_number text;
                BEGIN
                    IF TG_TABLE_NAME = 'journal_entries' THEN
                        IF NEW.status = 'Posted' AND EXISTS (
                            SELECT 1 FROM journal_lines WHERE journal_entry_id = NEW.id AND NOT is_posted) THEN
                            RAISE EXCEPTION 'Journal % is posted but some of its lines are not marked posted.', NEW.number;
                        END IF;
                    ELSE
                        SELECT status, number INTO parent_status, parent_number FROM journal_entries WHERE id = NEW.journal_entry_id;
                        IF NEW.is_posted IS DISTINCT FROM (parent_status = 'Posted') THEN
                            RAISE EXCEPTION 'Line % of journal % is marked posted = %, but the journal is %.',
                                NEW.line_number, coalesce(parent_number, NEW.journal_entry_id::text), NEW.is_posted, parent_status;
                        END IF;
                    END IF;
                    RETURN NULL;
                END $$;

                CREATE CONSTRAINT TRIGGER trg_journal_lines_posted_flag
                    AFTER INSERT OR UPDATE ON journal_lines
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION finance_check_line_posted_flag();

                CREATE CONSTRAINT TRIGGER trg_journal_entries_posted_flag
                    AFTER INSERT OR UPDATE OF status ON journal_entries
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW WHEN (NEW.status = 'Posted') EXECUTE FUNCTION finance_check_line_posted_flag();

                -- Company determines tenant. Without these the planner multiplies the two selectivities and, for a large
                -- company, underestimates its rows by half and picks slow plans.
                CREATE STATISTICS IF NOT EXISTS st_journal_lines_tenant_company (dependencies, mcv) ON tenant_id, company_id FROM journal_lines;
                CREATE STATISTICS IF NOT EXISTS st_journal_entries_tenant_company (dependencies, mcv) ON tenant_id, company_id FROM journal_entries;
                ANALYZE journal_lines;
                ANALYZE journal_entries;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP STATISTICS IF EXISTS st_journal_lines_tenant_company;
                DROP STATISTICS IF EXISTS st_journal_entries_tenant_company;
                DROP TRIGGER IF EXISTS trg_journal_entries_posted_flag ON journal_entries;
                DROP TRIGGER IF EXISTS trg_journal_lines_posted_flag ON journal_lines;
                DROP FUNCTION IF EXISTS finance_check_line_posted_flag();
                CREATE OR REPLACE FUNCTION finance_forbid_posted_line_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    parent_status text;
                    parent_number text;
                BEGIN
                    SELECT status, number INTO parent_status, parent_number
                    FROM journal_entries WHERE id = OLD.journal_entry_id;
                    IF parent_status = 'Posted' THEN
                        RAISE EXCEPTION 'Lines of posted journal % cannot be changed or deleted. Reverse it instead.', parent_number;
                    END IF;
                    IF TG_OP = 'DELETE' THEN
                        RETURN OLD;
                    END IF;
                    RETURN NEW;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "ix_journal_lines_posted_by_company_date",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "is_closing",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "is_posted",
                table: "journal_lines");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_tenant_id_company_id_entry_date",
                table: "journal_lines",
                columns: new[] { "tenant_id", "company_id", "entry_date" })
                .Annotation("Npgsql:IndexInclude", new[] { "account_id", "journal_entry_id", "base_debit", "base_credit" });
        }
    }
}
