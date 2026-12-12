using System;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PrivacyRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "anonymised_at",
                table: "parties",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "privacy_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    subject_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    action = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    performed_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    performed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_privacy_requests", x => x.id);
                    table.ForeignKey(
                        name: "fk_privacy_requests_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_privacy_requests_company_id_performed_at",
                table: "privacy_requests",
                columns: new[] { "company_id", "performed_at" });

            migrationBuilder.EnableTenantIsolation("privacy_requests");

            // The privacy register is append-only, like the audit trail it accounts for.
            // The audit trail stays append-only with one exception: erasing personal data for a data subject request. The database checks
            // that such an update only turns existing values into "[erased]", so it cannot be used to rewrite history.
            migrationBuilder.Sql("""
                CREATE TRIGGER trg_privacy_requests_append_only
                    BEFORE UPDATE OR DELETE ON privacy_requests
                    FOR EACH ROW EXECUTE FUNCTION finance_forbid_change();

                CREATE FUNCTION finance_is_redaction(old_changes jsonb, new_changes jsonb) RETURNS boolean
                LANGUAGE sql IMMUTABLE AS $$
                    SELECT (SELECT coalesce(array_agg(k ORDER BY k), '{}') FROM jsonb_object_keys(old_changes) k)
                         = (SELECT coalesce(array_agg(k ORDER BY k), '{}') FROM jsonb_object_keys(new_changes) k)
                       AND NOT EXISTS (
                           SELECT 1
                           FROM jsonb_each(new_changes) n
                           JOIN jsonb_each(old_changes) o ON o.key = n.key
                           WHERE n.value IS DISTINCT FROM o.value
                             AND NOT (
                                 jsonb_typeof(n.value) = 'object' AND jsonb_typeof(o.value) = 'object'
                                 AND (SELECT array_agg(k ORDER BY k) FROM jsonb_object_keys(n.value) k)
                                     IS NOT DISTINCT FROM (SELECT array_agg(k ORDER BY k) FROM jsonb_object_keys(o.value) k)
                                 AND (n.value -> 'Old' IS NOT DISTINCT FROM o.value -> 'Old' OR n.value -> 'Old' = '"[erased]"'::jsonb)
                                 AND (n.value -> 'New' IS NOT DISTINCT FROM o.value -> 'New' OR n.value -> 'New' = '"[erased]"'::jsonb)))
                $$;

                CREATE FUNCTION finance_audit_append_only() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'UPDATE'
                       AND current_setting('ecosys.audit_redaction', true) = 'on'
                       AND (NEW.id, NEW.tenant_id, NEW.entity_type, NEW.entity_id, NEW.action, NEW.user_id, NEW.occurred_at)
                           IS NOT DISTINCT FROM (OLD.id, OLD.tenant_id, OLD.entity_type, OLD.entity_id, OLD.action, OLD.user_id, OLD.occurred_at)
                       AND finance_is_redaction(OLD.changes, NEW.changes) THEN
                        RETURN NEW;
                    END IF;
                    RAISE EXCEPTION '% is append-only.', TG_TABLE_NAME;
                END $$;

                DROP TRIGGER trg_audit_entries_append_only ON audit_entries;
                CREATE TRIGGER trg_audit_entries_append_only
                    BEFORE UPDATE OR DELETE ON audit_entries
                    FOR EACH ROW EXECUTE FUNCTION finance_audit_append_only();

                -- Replaces the old and new values of the named fields with "[erased]" in the audit entries of the given records.
                -- The app role has no UPDATE right on audit_entries, so this function (running as its owner) is the only way in,
                -- and it is limited to the caller's tenant.
                CREATE FUNCTION finance_redact_audit(p_entity_type text, p_entity_ids text[], p_fields text[]) RETURNS integer
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = public, pg_temp AS $$
                DECLARE
                    redacted integer;
                BEGIN
                    PERFORM set_config('ecosys.audit_redaction', 'on', true);
                    UPDATE audit_entries a
                       SET changes = (
                           SELECT jsonb_object_agg(e.key,
                                      CASE WHEN e.key = ANY(p_fields) AND jsonb_typeof(e.value) = 'object' THEN
                                          e.value
                                          || jsonb_build_object('Old', CASE WHEN coalesce(e.value -> 'Old', 'null'::jsonb) = 'null'::jsonb THEN 'null'::jsonb ELSE '"[erased]"'::jsonb END)
                                          || jsonb_build_object('New', CASE WHEN coalesce(e.value -> 'New', 'null'::jsonb) = 'null'::jsonb THEN 'null'::jsonb ELSE '"[erased]"'::jsonb END)
                                      ELSE e.value END)
                           FROM jsonb_each(a.changes) e)
                     WHERE a.tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid
                       AND a.entity_type = p_entity_type
                       AND a.entity_id = ANY(p_entity_ids)
                       AND a.changes ?| p_fields;
                    GET DIAGNOSTICS redacted = ROW_COUNT;
                    PERFORM set_config('ecosys.audit_redaction', 'off', true);
                    RETURN redacted;
                END $$;

                REVOKE ALL ON FUNCTION finance_redact_audit(text, text[], text[]) FROM PUBLIC;
                """);
            migrationBuilder.Sql($"GRANT EXECUTE ON FUNCTION finance_redact_audit(text, text[], text[]) TO {TenantSecurity.AppRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS finance_redact_audit(text, text[], text[]);
                DROP TRIGGER IF EXISTS trg_audit_entries_append_only ON audit_entries;
                CREATE TRIGGER trg_audit_entries_append_only
                    BEFORE UPDATE OR DELETE ON audit_entries
                    FOR EACH ROW EXECUTE FUNCTION finance_forbid_change();
                DROP FUNCTION IF EXISTS finance_audit_append_only();
                DROP FUNCTION IF EXISTS finance_is_redaction(jsonb, jsonb);
                DROP TRIGGER IF EXISTS trg_privacy_requests_append_only ON privacy_requests;
                """);
            migrationBuilder.DisableTenantIsolation("privacy_requests");

            migrationBuilder.DropTable(
                name: "privacy_requests");

            migrationBuilder.DropColumn(
                name: "anonymised_at",
                table: "parties");
        }
    }
}
