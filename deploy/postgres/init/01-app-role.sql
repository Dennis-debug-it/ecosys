-- Runs once, when the development database volume is first created.
-- The API connects as this role: it owns no tables and cannot bypass row-level security.
CREATE ROLE ecosys_finance_app LOGIN PASSWORD 'ecosys-app-dev-password';
