# Ecosys Finance: web app

React 19, TypeScript, Tailwind 4 and TanStack Query, built with Vite. It talks only to the REST API in [`backend/`](../backend/README.md).

## Run locally

Start the API on port 8080 (`docker compose up -d --build` from the repository root, or `dotnet run` in `backend/` with `ASPNETCORE_URLS=http://localhost:8080`), then:

```bash
npm install
```

```bash
npm run dev
```

Open http://localhost:5173. Vite proxies `/api` and `/dev` to `ECOSYS_API_URL` (default http://localhost:8080).

Sign in with any user name. The Development API's `/dev/token` issues a token with every permission, on the Enterprise edition. The tenant field keeps the same books between sessions; a new tenant starts empty. Create a company from the Kenyan chart template, and it opens with its first fiscal year.

## Check

```bash
npm run typecheck
```

```bash
npm test
```

```bash
npm run build
```

CI runs all three on every change under `frontend/`.

## What it covers

| Area | Screens |
|---|---|
| General ledger | Chart of accounts and account ledgers; journals with dimensions, attachments, submit, approve, return, reverse and auto-reversal; recurring journals; foreign currency revaluation |
| Receivables and payables | Customers and suppliers with statements (emailed or downloaded); invoices, bills and credit notes; recurring invoices; payment reminders; receipts and payments with allocations |
| Cash and banking | Bank and cash accounts, statement import, auto-match, matching or booking each line, reconciliation; M-Pesa endpoints and the review queue |
| Reports | Trial balance, profit and loss, balance sheet, cash flow statement, ageing with control account reconciliation, PDF and Excel exports. Reports print cleanly from the browser. |
| Tax | VAT return, withholding tax certificates, KRA eTIMS settings and submissions |
| Setup | Periods, approval cover (delegations), email outbox, notifications, data migration imports including monthly history |
| Professional | Dimensions (cost centres, departments, projects) and posting rules; budgets and forecasts with the period grid, CSV import, approval and roll-forward; budget vs actual, rolling forecast, project profitability (with committed cost and backlog); fixed assets (categories, register, capitalise, revalue, impair, transfer, dispose, monthly depreciation, movement schedule, ledger check, wear and tear and deferred tax, maintenance and cost of ownership); expense claims with receipts, manager and finance approval and reimbursement |
| Enterprise | Integration inbox (events, payloads, retry, ignore, account maps); orders and purchase orders (order book and committed cost); intercompany accounts, transactions posted in both companies, reconciliation; consolidation groups with the consolidated trial balance, translation rates and group adjustments; insights (ratios and findings) and a 13-week cash forecast |

Navigation shows only what the company's edition includes (from `GET /api/v1/entitlements`); the API answers `403 edition_required` for the rest. Buttons for actions the user's token does not permit are hidden; the API enforces the same permissions.

## Layout

| Folder | Contents |
|---|---|
| `src/api` | Fetch client (problem responses become `ApiError`), API types and query hooks |
| `src/auth` | Session: the access token in session storage, its claims and permissions |
| `src/components` | Form controls, tables, account and party pickers, the journal lines editor, the company layout |
| `src/pages` | One file per area |
| `src/lib` | Formatting: money in minor units, dates in Africa/Nairobi |

## Production

The Docker image (`frontend/Dockerfile`, built from the repository root) serves the built app from Nginx, with the API behind `/api`.

Users sign in through Ecosys authentication with OpenID Connect, Authorization Code flow with PKCE, as a public client (no secret in the browser). Tokens are kept in session storage and renewed with the refresh token before they expire. The same image runs in every environment: at start-up the container writes `/config.json` and the Content-Security-Policy from these variables.

| Variable | Purpose |
|---|---|
| `OIDC_AUTHORITY` | Issuer URL of Ecosys authentication (https) |
| `OIDC_CLIENT_ID` | The web app's client id. Register `https://<host>/auth/callback` as its redirect URI and `https://<host>/` as its post-logout redirect URI. |
| `OIDC_SCOPE` | Optional, default `openid profile offline_access` |
| `DEV_SIGN_IN` | `true` to show the Development sign-in (Docker Compose sets it) |

Under `npm run dev` there is no `/config.json`, so the app offers the Development sign-in.
