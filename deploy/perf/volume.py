#!/usr/bin/env python3
"""
Loads an installation to production volume for the go-live volume test (docs/nfr.md), then prints what it loaded.

Companies, customers, suppliers and dimensions are created through the API, like any user would. A year of posted
journals, sales invoices, supplier bills, receipts and payments is then generated in bulk by volume.sql, straight into
the database, in the same shape the API writes. Each company gets its own run of volume.sql.

Run it against a test copy only, never production: volume.sql bypasses triggers while it loads, then checks that every
generated journal balances. It needs the Development /dev/token endpoint (or --token per tenant is not supported) and
psql with an owner connection.

  python3 deploy/perf/volume.py --url http://localhost:5090 --pg "host=localhost dbname=ecosys_volume user=postgres"

Default layout: one tenant with one company at peak volume (2.4 million lines and 240,000 documents a year) and four at
expected volume, plus 14 other tenants with one company each at expected volume. About 7 million journal lines in all.
"""
import argparse, json, os, subprocess, sys, time, urllib.request, uuid
from concurrent.futures import ThreadPoolExecutor

p = argparse.ArgumentParser()
p.add_argument("--url", default="http://localhost:8080")
p.add_argument("--pg", required=True, help="libpq connection string for the database owner")
p.add_argument("--peak-companies", type=int, default=1)
p.add_argument("--expected-companies", type=int, default=4, help="extra companies at expected volume in the peak tenant")
p.add_argument("--other-tenants", type=int, default=14)
p.add_argument("--scale", type=float, default=1.0, help="multiply every volume, e.g. 0.01 for a quick check")
p.add_argument("--out", default="volume-tenants.json", help="where to write the tenant and company ids for baseline.py")
args = p.parse_args()

# Lines a year: 4 per general journal, about 4.8 per document (3 for the document, 2 for the 90% that are paid).
PROFILES = {
    "peak": dict(journals=312_000, ar_docs=140_000, ap_docs=100_000, customers=2_000, suppliers=800, cost_centres=20, departments=8, projects=100),
    "expected": dict(journals=31_200, ar_docs=14_000, ap_docs=10_000, customers=300, suppliers=120, cost_centres=6, departments=4, projects=15),
}


def call(method, path, body=None, token=None, tenant=None):
    headers = {"content-type": "application/json"}
    if token: headers["authorization"] = f"Bearer {token}"
    req = urllib.request.Request(args.url + path, method=method, data=json.dumps(body).encode() if body is not None else None, headers=headers)
    with urllib.request.urlopen(req, timeout=300) as response:
        data = response.read()
    return json.loads(data) if data else None


def scaled(n):
    return max(1, int(n * args.scale))


def company(tenant, token, code, profile):
    c = call("POST", "/api/v1/companies", {"code": code, "name": f"Volume {code}", "baseCurrency": "KES", "taxPin": "P051111111A", "template": "kenya-sme"}, token)
    base = f"/api/v1/companies/{c['id']}"
    call("POST", f"{base}/fiscal-years", {"name": "FY2026", "startDate": "2026-01-01", "endDate": "2026-12-31"}, token)
    p = PROFILES[profile]
    work = [("/dimensions", {"type": t, "code": f"{prefix}{i:03d}", "name": f"{t} {i}"})
            for t, prefix, n in (("CostCentre", "CC", p["cost_centres"]), ("Department", "DP", p["departments"]), ("Project", "PR", p["projects"]))
            for i in range(scaled(n))]
    work += [("/customers", {"code": f"C{i:05d}", "name": f"Customer {i}"}) for i in range(scaled(p["customers"]))]
    work += [("/suppliers", {"code": f"S{i:05d}", "name": f"Supplier {i}"}) for i in range(scaled(p["suppliers"]))]
    with ThreadPoolExecutor(16) as pool:
        list(pool.map(lambda w: call("POST", base + w[0], w[1], token), work))

    started = time.perf_counter()
    variables = dict(tenant=tenant, company=c["id"], currency="KES", year="2026",
                     journals=scaled(p["journals"]), ar_docs=scaled(p["ar_docs"]), ap_docs=scaled(p["ap_docs"]))
    command = ["psql", args.pg, "-q", "-X", "-f", os.path.join(os.path.dirname(__file__), "volume.sql")]
    for k, v in variables.items(): command += ["-v", f"{k}={v}"]
    subprocess.run(command, check=True, stdout=subprocess.DEVNULL)
    print(f"  {code} ({profile}): loaded in {time.perf_counter() - started:.0f} s", flush=True)
    return {"id": c["id"], "code": code, "profile": profile}


def tenant(index, profiles):
    t = str(uuid.uuid4())
    token = call("POST", "/dev/token", {"tenantId": t, "userId": "volume@example.test"})["access_token"]
    return {"tenant": t, "companies": [company(t, token, f"V{index:02d}{n:02d}", profile) for n, profile in enumerate(profiles)]}


started = time.perf_counter()
layout = [["peak"] * args.peak_companies + ["expected"] * args.expected_companies] + [["expected"]] * args.other_tenants
tenants = []
for i, profiles in enumerate(layout):
    print(f"Tenant {i + 1} of {len(layout)}", flush=True)
    tenants.append(tenant(i, profiles))
with open(args.out, "w") as f:
    json.dump(tenants, f, indent=2)

subprocess.run(["psql", args.pg, "-q", "-X", "-c", "ANALYZE"], check=True)
counts = subprocess.run(["psql", args.pg, "-At", "-X", "-c",
                         "SELECT (SELECT count(*) FROM journal_lines), (SELECT count(*) FROM journal_entries), (SELECT count(*) FROM trade_documents), "
                         "(SELECT count(*) FROM settlements), (SELECT count(*) FROM allocations), pg_size_pretty(pg_database_size(current_database()))"],
                        check=True, capture_output=True, text=True).stdout.strip().split("|")
print(f"Loaded in {time.perf_counter() - started:.0f} s: {int(counts[0]):,} journal lines in {int(counts[1]):,} journals, {int(counts[2]):,} documents, "
      f"{int(counts[3]):,} receipts and payments, {int(counts[4]):,} allocations; database {counts[5]}. Ids in {args.out}.")
