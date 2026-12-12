-- Loads one company-year of posted data in bulk, in the shape the API writes, for volume testing.
-- Run by deploy/perf/volume.py as the database owner, on a test copy only: it bypasses triggers while loading
-- and checks afterwards that every generated journal balances.
--
-- Variables: tenant, company, currency, journals (general journals of 4 lines), ar_docs, ap_docs, year.
-- Each sales invoice and supplier bill has its own 3-line journal; 90% are paid by a receipt or payment (2 lines)
-- with an allocation, so ageing sees realistic open items. Lines per year = 4 x journals + about 4.8 x documents.
\set ON_ERROR_STOP on
SET session_replication_role = replica;
SELECT setseed(0.42);
SELECT set_config('vl.company', :'company', false);
BEGIN;

CREATE TEMP TABLE v_exp ON COMMIT DROP AS
  SELECT row_number() OVER (ORDER BY code) - 1 AS n, id FROM accounts
  WHERE company_id = :'company' AND type = 'Expense' AND is_postable AND NOT is_control_account AND is_active AND code NOT LIKE '69%';
CREATE TEMP TABLE v_rev ON COMMIT DROP AS
  SELECT row_number() OVER (ORDER BY code) - 1 AS n, id FROM accounts
  WHERE company_id = :'company' AND type = 'Revenue' AND is_postable AND NOT is_control_account AND is_active AND code LIKE '4%' AND code < '4900';
CREATE TEMP TABLE v_cc ON COMMIT DROP AS SELECT row_number() OVER (ORDER BY code) - 1 AS n, id FROM dimensions WHERE company_id = :'company' AND type = 'CostCentre';
CREATE TEMP TABLE v_dep ON COMMIT DROP AS SELECT row_number() OVER (ORDER BY code) - 1 AS n, id FROM dimensions WHERE company_id = :'company' AND type = 'Department';
CREATE TEMP TABLE v_prj ON COMMIT DROP AS SELECT row_number() OVER (ORDER BY code) - 1 AS n, id FROM dimensions WHERE company_id = :'company' AND type = 'Project';
CREATE TEMP TABLE v_cust ON COMMIT DROP AS
  SELECT row_number() OVER (ORDER BY code) - 1 AS n, id, control_account_id AS ctl FROM parties WHERE company_id = :'company' AND ledger = 'Receivables';
CREATE TEMP TABLE v_supp ON COMMIT DROP AS
  SELECT row_number() OVER (ORDER BY code) - 1 AS n, id, control_account_id AS ctl FROM parties WHERE company_id = :'company' AND ledger = 'Payables';
CREATE TEMP TABLE v_per ON COMMIT DROP AS SELECT id, start_date, end_date, number FROM accounting_periods WHERE company_id = :'company';

SELECT (SELECT count(*) FROM v_exp) AS n_exp, (SELECT count(*) FROM v_rev) AS n_rev, (SELECT count(*) FROM v_cc) AS n_cc,
       (SELECT count(*) FROM v_dep) AS n_dep, (SELECT count(*) FROM v_prj) AS n_prj,
       (SELECT count(*) FROM v_cust) AS n_cust, (SELECT count(*) FROM v_supp) AS n_supp \gset
SELECT id AS bank FROM accounts WHERE company_id = :'company' AND code = '1110' \gset
SELECT id AS accrued FROM accounts WHERE company_id = :'company' AND code = '2300' \gset
SELECT id AS vat16, sales_account_id AS vat_out, purchase_account_id AS vat_in FROM tax_codes WHERE company_id = :'company' AND code = 'VAT16' \gset

-- Dates fall on any day of the year; the period is the one containing the date.
CREATE FUNCTION pg_temp.period(d date) RETURNS uuid LANGUAGE sql STABLE AS
  $$ SELECT id FROM v_per WHERE d BETWEEN start_date AND end_date ORDER BY number LIMIT 1 $$;

-- General journals: two expense lines with dimensions, against the bank and accrued expenses.
CREATE TEMP TABLE v_gj ON COMMIT DROP AS
SELECT g, gen_random_uuid() AS id, make_date(:year, 1, 1) + floor(random() * 365)::int AS d,
       round((100 + random() * 99900)::numeric, 2) AS a, round((50 + random() * 49950)::numeric, 2) AS b,
       floor(random() * :n_exp)::int AS e1, floor(random() * :n_exp)::int AS e2,
       CASE WHEN random() < 0.6 THEN floor(random() * :n_cc)::int END AS cc,
       CASE WHEN random() < 0.4 THEN floor(random() * :n_dep)::int END AS dep,
       CASE WHEN random() < 0.2 THEN floor(random() * :n_prj)::int END AS prj
FROM generate_series(1, :journals) g;

INSERT INTO journal_entries (id, tenant_id, company_id, number, type, status, entry_date, period_id, description, source_system, source_reference,
                             created_by, created_at, posted_by, posted_at)
SELECT id, :'tenant'::uuid, :'company'::uuid, 'VL-J-' || lpad(g::text, 7, '0'), 'System', 'Posted', d, pg_temp.period(d), 'Volume load ' || g, 'VOLUME', 'J-' || g,
       'volume-load', now(), 'volume-load', now()
FROM v_gj;

INSERT INTO journal_lines (id, tenant_id, company_id, entry_date, journal_entry_id, line_number, account_id, currency_code, exchange_rate, debit, credit,
                           base_debit, base_credit, is_base_only, is_posted, is_closing, cost_centre_id, department_id, project_id)
SELECT gen_random_uuid(), :'tenant'::uuid, :'company'::uuid, j.d, j.id, x.ln, x.acc, :'currency'::char(3), 1, x.dr, x.cr, x.dr, x.cr, false, true, false, x.cc, x.dep, x.prj
FROM v_gj j
JOIN v_exp e1 ON e1.n = j.e1 JOIN v_exp e2 ON e2.n = j.e2
LEFT JOIN v_cc cc ON cc.n = j.cc LEFT JOIN v_dep dp ON dp.n = j.dep LEFT JOIN v_prj pj ON pj.n = j.prj
CROSS JOIN LATERAL (VALUES
  (1, e1.id, j.a, 0::numeric, cc.id, dp.id, pj.id),
  (2, e2.id, j.b, 0::numeric, cc.id, dp.id, pj.id),
  (3, :'bank'::uuid, 0::numeric, j.a, NULL::uuid, NULL::uuid, NULL::uuid),
  (4, :'accrued'::uuid, 0::numeric, j.b, NULL::uuid, NULL::uuid, NULL::uuid)) AS x(ln, acc, dr, cr, cc, dep, prj);

-- Sales invoices (Receivables) and supplier bills (Payables), one line each at 16% VAT.
CREATE TEMP TABLE v_doc ON COMMIT DROP AS
SELECT ledger, g, gen_random_uuid() AS id, gen_random_uuid() AS jid, gen_random_uuid() AS sid, gen_random_uuid() AS sjid,
       d, net, round(net * 0.16, 2) AS tax, net + round(net * 0.16, 2) AS total, party, ctl, acc, prj,
       CASE WHEN r < 0.9 AND d + 10 + g % 50 <= make_date(:year, 12, 31) THEN d + 10 + g % 50 END AS paid_on
FROM (
  SELECT 'Receivables' AS ledger, g, make_date(:year, 1, 1) + floor(random() * 365)::int AS d, round((1000 + random() * 199000)::numeric, 2) AS net,
         c.id AS party, c.ctl, rv.id AS acc, pj.id AS prj, random() AS r
  FROM generate_series(1, :ar_docs) g
  CROSS JOIN LATERAL (SELECT floor(random() * :n_cust)::int AS cu, floor(random() * :n_rev)::int AS rv,
                             CASE WHEN random() < 0.3 THEN floor(random() * :n_prj)::int END AS pr, g AS keep) k
  JOIN v_cust c ON c.n = k.cu JOIN v_rev rv ON rv.n = k.rv LEFT JOIN v_prj pj ON pj.n = k.pr
  UNION ALL
  SELECT 'Payables', g, make_date(:year, 1, 1) + floor(random() * 365)::int, round((500 + random() * 149500)::numeric, 2),
         s.id, s.ctl, e.id, pj.id, random()
  FROM generate_series(1, :ap_docs) g
  CROSS JOIN LATERAL (SELECT floor(random() * :n_supp)::int AS su, floor(random() * :n_exp)::int AS ex,
                             CASE WHEN random() < 0.3 THEN floor(random() * :n_prj)::int END AS pr, g AS keep) k
  JOIN v_supp s ON s.n = k.su JOIN v_exp e ON e.n = k.ex LEFT JOIN v_prj pj ON pj.n = k.pr
) x;

INSERT INTO journal_entries (id, tenant_id, company_id, number, type, status, entry_date, period_id, description, source_system, source_reference,
                             created_by, created_at, posted_by, posted_at)
SELECT jid, :'tenant'::uuid, :'company'::uuid, CASE WHEN ledger = 'Receivables' THEN 'VL-SI-' ELSE 'VL-PB-' END || lpad(g::text, 7, '0'), 'System', 'Posted', d,
       pg_temp.period(d), CASE WHEN ledger = 'Receivables' THEN 'Sales invoice ' ELSE 'Supplier bill ' END || g,
       CASE WHEN ledger = 'Receivables' THEN 'AR' ELSE 'AP' END, id::text, 'volume-load', now(), 'volume-load', now()
FROM v_doc
UNION ALL
SELECT sjid, :'tenant'::uuid, :'company'::uuid, CASE WHEN ledger = 'Receivables' THEN 'VL-RC-' ELSE 'VL-PY-' END || lpad(g::text, 7, '0'), 'System', 'Posted', paid_on,
       pg_temp.period(paid_on), CASE WHEN ledger = 'Receivables' THEN 'Receipt ' ELSE 'Payment ' END || g,
       CASE WHEN ledger = 'Receivables' THEN 'AR' ELSE 'AP' END, sid::text, 'volume-load', now(), 'volume-load', now()
FROM v_doc WHERE paid_on IS NOT NULL;

INSERT INTO journal_lines (id, tenant_id, company_id, entry_date, journal_entry_id, line_number, account_id, currency_code, exchange_rate, debit, credit,
                           base_debit, base_credit, is_base_only, is_posted, is_closing, project_id)
SELECT gen_random_uuid(), :'tenant'::uuid, :'company'::uuid, d.d, x.jid, x.ln, x.acc, :'currency'::char(3), 1, x.dr, x.cr, x.dr, x.cr, false, true, false, x.prj
FROM v_doc d CROSS JOIN LATERAL (VALUES
  -- Sales invoice: debit the customer control, credit revenue and output VAT. A bill is the mirror image.
  (d.jid, 1, d.ctl, CASE WHEN d.ledger = 'Receivables' THEN d.total ELSE 0 END, CASE WHEN d.ledger = 'Receivables' THEN 0 ELSE d.total END, NULL::uuid),
  (d.jid, 2, d.acc, CASE WHEN d.ledger = 'Receivables' THEN 0 ELSE d.net END, CASE WHEN d.ledger = 'Receivables' THEN d.net ELSE 0 END, d.prj),
  (d.jid, 3, CASE WHEN d.ledger = 'Receivables' THEN :'vat_out'::uuid ELSE :'vat_in'::uuid END,
   CASE WHEN d.ledger = 'Receivables' THEN 0 ELSE d.tax END, CASE WHEN d.ledger = 'Receivables' THEN d.tax ELSE 0 END, NULL::uuid)) AS x(jid, ln, acc, dr, cr, prj)
UNION ALL
SELECT gen_random_uuid(), :'tenant'::uuid, :'company'::uuid, d.paid_on, x.jid, x.ln, x.acc, :'currency'::char(3), 1, x.dr, x.cr, x.dr, x.cr, false, true, false, NULL
FROM v_doc d CROSS JOIN LATERAL (VALUES
  (d.sjid, 1, :'bank'::uuid, CASE WHEN d.ledger = 'Receivables' THEN d.total ELSE 0 END, CASE WHEN d.ledger = 'Receivables' THEN 0 ELSE d.total END),
  (d.sjid, 2, d.ctl, CASE WHEN d.ledger = 'Receivables' THEN 0 ELSE d.total END, CASE WHEN d.ledger = 'Receivables' THEN d.total ELSE 0 END)) AS x(jid, ln, acc, dr, cr)
WHERE d.paid_on IS NOT NULL;

INSERT INTO trade_documents (id, tenant_id, company_id, ledger, kind, party_id, status, number, date, due_date, currency_code, exchange_rate, reference,
                             net_amount, tax_amount, total, base_total, allocated_amount, allocated_base, control_account_id, journal_id,
                             created_by, created_at, submitted_by, submitted_at, posted_by, posted_at, etims_status)
SELECT id, :'tenant'::uuid, :'company'::uuid, ledger, 'Invoice', party, 'Posted', CASE WHEN ledger = 'Receivables' THEN 'VL-INV-' ELSE 'VL-BILL-' END || lpad(g::text, 7, '0'),
       d, d + 30, :'currency'::char(3), 1, CASE WHEN ledger = 'Payables' THEN 'SINV-' || g END,
       net, tax, total, total, CASE WHEN paid_on IS NULL THEN 0 ELSE total END, CASE WHEN paid_on IS NULL THEN 0 ELSE total END, ctl, jid,
       'volume-load', now(), CASE WHEN ledger = 'Payables' THEN 'volume-load' END, CASE WHEN ledger = 'Payables' THEN now() END, 'volume-load', now(),
       'NotRequired'
FROM v_doc;

INSERT INTO trade_document_lines (id, tenant_id, document_id, line_number, account_id, description, quantity, unit_price, discount_percent, tax_code_id,
                                  net_amount, tax_amount, project_id)
SELECT gen_random_uuid(), :'tenant'::uuid, id, 1, acc, CASE WHEN ledger = 'Receivables' THEN 'Services' ELSE 'Supplies' END, 1, net, 0, :'vat16'::uuid, net, tax, prj
FROM v_doc;

INSERT INTO settlements (id, tenant_id, company_id, ledger, party_id, status, number, date, bank_account_id, currency_code, exchange_rate, cash_amount,
                         withholding_amount, method, reference, base_total, allocated_amount, allocated_base, control_account_id, journal_id,
                         created_by, created_at, posted_by, posted_at)
SELECT sid, :'tenant'::uuid, :'company'::uuid, ledger, party, 'Posted', CASE WHEN ledger = 'Receivables' THEN 'VL-RC-' ELSE 'VL-PY-' END || lpad(g::text, 7, '0'),
       paid_on, :'bank'::uuid, :'currency'::char(3), 1, total, 0, 'BankTransfer', 'TRF-' || g, total, total, total, ctl, sjid, 'volume-load', now(), 'volume-load', now()
FROM v_doc WHERE paid_on IS NOT NULL;

INSERT INTO allocations (id, tenant_id, company_id, ledger, party_id, source_type, source_id, target_document_id, date, amount, target_base, source_base,
                         exchange_difference, created_by, created_at)
SELECT gen_random_uuid(), :'tenant'::uuid, :'company'::uuid, ledger, party, 'Settlement', sid, id, paid_on, total, total, total, 0, 'volume-load', now()
FROM v_doc WHERE paid_on IS NOT NULL;

-- Every generated journal must balance and have a period, exactly as the posting engine guarantees.
DO $$
DECLARE bad int;
BEGIN
  SELECT count(*) INTO bad FROM (
    SELECT e.id FROM journal_entries e JOIN journal_lines l ON l.journal_entry_id = e.id
    WHERE e.created_by = 'volume-load' AND e.company_id = current_setting('vl.company')::uuid
    GROUP BY e.id, e.period_id HAVING sum(l.base_debit) <> sum(l.base_credit) OR e.period_id IS NULL) x;
  IF bad > 0 THEN RAISE EXCEPTION '% generated journals do not balance or have no period', bad; END IF;
END $$;

COMMIT;
SET session_replication_role = origin;
