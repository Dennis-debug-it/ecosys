-- What a backup holds, as one JSON line. backup.sh records it; restore-test.sh compares a restored copy with it.
-- Run with row_security off, as a role that bypasses row-level security, so the counts cover every tenant.
SELECT json_build_object(
    'database', current_database(),
    'server_version', current_setting('server_version'),
    'taken_at', to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
    'migration', (SELECT max(migration_id) FROM __ef_migrations_history),
    'migrations', (SELECT count(*) FROM __ef_migrations_history),
    'tenants', (SELECT count(DISTINCT tenant_id) FROM companies),
    'companies', (SELECT count(*) FROM companies),
    'journal_entries', (SELECT count(*) FROM journal_entries),
    'journal_lines', (SELECT count(*) FROM journal_lines),
    'posted_debits', (SELECT coalesce(sum(l.base_debit), 0)::text FROM journal_lines l JOIN journal_entries j ON j.id = l.journal_entry_id WHERE j.status = 'Posted'),
    'posted_credits', (SELECT coalesce(sum(l.base_credit), 0)::text FROM journal_lines l JOIN journal_entries j ON j.id = l.journal_entry_id WHERE j.status = 'Posted'),
    'trade_documents', (SELECT count(*) FROM trade_documents),
    'audit_entries', (SELECT count(*) FROM audit_entries),
    'stored_files', (SELECT count(*) FROM stored_files),
    'forced_rls_tables', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                          WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relforcerowsecurity),
    'integrity_triggers', (SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal AND tgname LIKE 'trg\_%')
)::text;
