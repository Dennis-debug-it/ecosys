# Ecosys

Ecosys Finance: the financial management module of the Ecosys platform. See the [feature plan](Ecosys_Finance_Module_Plan.md).

| Folder | Contents |
|---|---|
| [`backend/`](backend/README.md) | ASP.NET Core API, EF Core, PostgreSQL: the Essentials edition. |
| [`frontend/`](frontend/README.md) | React web app. |
| [`docs/`](docs/decisions.md) | Design decisions taken in the code; [release acceptance tests](docs/acceptance.md); [pilot pack](docs/pilot.md); [non-functional targets](docs/nfr.md); [operations, backups and disaster recovery](docs/operations.md); [compliance pack](docs/compliance.md) (data protection, retention, tax adviser checklist). |
| `deploy/` | Nginx configuration (serves the web app and proxies `/api` to the API); `backup/` backup, restore and restore-test scripts; `perf/` the performance baseline. |
| `docker-compose.yml` | Local stack: PostgreSQL, API and Nginx. |

## Quick start

```bash
docker compose up -d --build
```

The web app and API are then at http://localhost:8080. Health check: http://localhost:8080/health. Getting a development token and making a first posting is described in [backend/README.md](backend/README.md#try-it).
