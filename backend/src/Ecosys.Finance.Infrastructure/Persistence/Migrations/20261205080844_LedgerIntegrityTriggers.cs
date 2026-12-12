using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Database-level ledger guarantees, so they hold even for writes that bypass the application:
    /// posted journals and their lines cannot be changed or deleted; audit and period history are
    /// append-only; and at commit every posted journal has at least two lines and balances.
    /// </summary>
    public partial class LedgerIntegrityTriggers : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE FUNCTION finance_forbid_posted_journal_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD.status = 'Posted' THEN
                        RAISE EXCEPTION 'Posted journal % cannot be changed or deleted. Reverse it instead.', OLD.number;
                    END IF;
                    IF TG_OP = 'DELETE' THEN
                        RETURN OLD;
                    END IF;
                    RETURN NEW;
                END $$;

                CREATE TRIGGER trg_journal_entries_immutable
                    BEFORE UPDATE OR DELETE ON journal_entries
                    FOR EACH ROW EXECUTE FUNCTION finance_forbid_posted_journal_change();

                CREATE FUNCTION finance_forbid_posted_line_change() RETURNS trigger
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

                CREATE TRIGGER trg_journal_lines_immutable
                    BEFORE UPDATE OR DELETE ON journal_lines
                    FOR EACH ROW EXECUTE FUNCTION finance_forbid_posted_line_change();

                CREATE FUNCTION finance_check_journal_balanced() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    journal_id uuid;
                    journal_status text;
                    total_debit numeric;
                    total_credit numeric;
                    line_count integer;
                BEGIN
                    IF TG_TABLE_NAME = 'journal_entries' THEN
                        journal_id := NEW.id;
                    ELSE
                        journal_id := NEW.journal_entry_id;
                    END IF;

                    SELECT status INTO journal_status FROM journal_entries WHERE id = journal_id;
                    IF journal_status = 'Posted' THEN
                        SELECT COALESCE(SUM(base_debit), 0), COALESCE(SUM(base_credit), 0), COUNT(*)
                        INTO total_debit, total_credit, line_count
                        FROM journal_lines WHERE journal_entry_id = journal_id;

                        IF line_count < 2 OR total_debit <> total_credit THEN
                            RAISE EXCEPTION 'Posted journal % does not balance: % lines, debits %, credits %.',
                                journal_id, line_count, total_debit, total_credit;
                        END IF;
                    END IF;
                    RETURN NULL;
                END $$;

                CREATE CONSTRAINT TRIGGER trg_journal_entries_balanced
                    AFTER INSERT OR UPDATE ON journal_entries
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION finance_check_journal_balanced();

                CREATE CONSTRAINT TRIGGER trg_journal_lines_balanced
                    AFTER INSERT ON journal_lines
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION finance_check_journal_balanced();

                CREATE FUNCTION finance_forbid_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION '% is append-only.', TG_TABLE_NAME;
                END $$;

                CREATE TRIGGER trg_audit_entries_append_only
                    BEFORE UPDATE OR DELETE ON audit_entries
                    FOR EACH ROW EXECUTE FUNCTION finance_forbid_change();

                CREATE TRIGGER trg_period_status_changes_append_only
                    BEFORE UPDATE OR DELETE ON period_status_changes
                    FOR EACH ROW EXECUTE FUNCTION finance_forbid_change();
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_period_status_changes_append_only ON period_status_changes;
                DROP TRIGGER IF EXISTS trg_audit_entries_append_only ON audit_entries;
                DROP FUNCTION IF EXISTS finance_forbid_change();
                DROP TRIGGER IF EXISTS trg_journal_lines_balanced ON journal_lines;
                DROP TRIGGER IF EXISTS trg_journal_entries_balanced ON journal_entries;
                DROP FUNCTION IF EXISTS finance_check_journal_balanced();
                DROP TRIGGER IF EXISTS trg_journal_lines_immutable ON journal_lines;
                DROP FUNCTION IF EXISTS finance_forbid_posted_line_change();
                DROP TRIGGER IF EXISTS trg_journal_entries_immutable ON journal_entries;
                DROP FUNCTION IF EXISTS finance_forbid_posted_journal_change();
                """);
        }
    }
}
