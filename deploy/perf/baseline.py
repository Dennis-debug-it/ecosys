#!/usr/bin/env python3
"""
Performance baseline for the Finance API: posting throughput and latency, document posting, and report response times.
Results are what docs/nfr.md compares against its targets.

It creates its own company (Kenyan SME chart, FY2026) and posts into it, so run it against a test or staging installation only,
never production. Turn rate limits off for the run (RateLimiting__Enabled=false), or they cap throughput at 600 requests a minute.

  python3 deploy/perf/baseline.py --url http://localhost:8080 --postings 3000 --clients 8
  python3 deploy/perf/baseline.py --rate 50 --postings 3000  # latency at the target rate, not at saturation
  python3 deploy/perf/baseline.py --token "$TOKEN"          # a token with finance.* for a test tenant
  python3 deploy/perf/baseline.py --tenant T --company C     # an existing company, e.g. one loaded by volume.py

Without --token it asks the Development-only /dev/token endpoint for one. With --company it posts into that company
(which must have FY2026 open) instead of creating one; reports then run over everything the company holds.
"""
import argparse, json, random, time, urllib.request, uuid
from concurrent.futures import ThreadPoolExecutor

p = argparse.ArgumentParser()
p.add_argument("--url", default="http://localhost:8080")
p.add_argument("--token")
p.add_argument("--tenant", default=str(uuid.uuid4()))
p.add_argument("--postings", type=int, default=3000)
p.add_argument("--clients", type=int, default=8)
p.add_argument("--rate", type=float, help="send postings at this steady rate a second (open loop) instead of as fast as the clients can")
p.add_argument("--invoices", type=int, default=100)
p.add_argument("--company", help="post into and report on this existing company instead of creating one")
p.add_argument("--runs", type=int, default=7, help="times each report runs; the median and worst are printed")
args = p.parse_args()


def call(method, path, body=None, token=None):
    req = urllib.request.Request(args.url + path, method=method, data=json.dumps(body).encode() if body is not None else None,
                                 headers={"content-type": "application/json", **({"authorization": f"Bearer {token}"} if token else {})})
    started = time.perf_counter()
    with urllib.request.urlopen(req, timeout=120) as response:
        data = response.read()
    return (time.perf_counter() - started) * 1000, (json.loads(data) if data else None)


def pct(values, p):
    values = sorted(values)
    return values[min(len(values) - 1, int(p * len(values)))]


token = args.token or call("POST", "/dev/token", {"tenantId": args.tenant, "userId": "perf@example.test"})[1]["access_token"]
if args.company:
    base = f"/api/v1/companies/{args.company}"
else:
    code = "PERF" + uuid.uuid4().hex[:4].upper()
    company = call("POST", "/api/v1/companies", {"code": code, "name": "Performance baseline", "baseCurrency": "KES", "taxPin": "P051111111A",
                                                 "template": "kenya-sme"}, token)[1]
    base = f"/api/v1/companies/{company['id']}"
    call("POST", f"{base}/fiscal-years", {"name": "FY2026", "startDate": "2026-01-01", "endDate": "2026-12-31"}, token)
run = uuid.uuid4().hex[:6]
accounts = {a["code"]: a["id"] for a in call("GET", f"{base}/accounts", None, token)[1]}
expenses = [accounts[c] for c in ("6100", "6200", "6300") if c in accounts]


def post(i):
    amount = random.randint(100, 100_000)
    return call("POST", f"{base}/postings", {
        "idempotencyKey": f"perf-{run}-{i}", "sourceSystem": "Perf", "sourceReference": f"P-{run}-{i}",
        "entryDate": f"2026-{i % 12 + 1:02d}-{i % 27 + 1:02d}", "description": f"Baseline {i}",
        "lines": [{"accountId": random.choice(expenses), "debit": amount, "credit": 0}, {"accountId": accounts["1110"], "debit": 0, "credit": amount}],
    }, token)[0]


started = time.perf_counter()
if args.rate:
    # Open loop: posting i is sent at started + i / rate whatever happened to earlier ones, as independent users would,
    # so latency shows the service at that load rather than the queue a fixed set of busy clients builds.
    def paced(i):
        time.sleep(max(0.0, started + i / args.rate - time.perf_counter()))
        return post(i)
    with ThreadPoolExecutor(max(args.clients, int(args.rate * 2))) as pool:
        latencies = list(pool.map(paced, range(args.postings)))
    mode = f"at a steady {args.rate:g}/s"
else:
    with ThreadPoolExecutor(args.clients) as pool:
        latencies = list(pool.map(post, range(args.postings)))
    mode = f"with {args.clients} clients"
elapsed = time.perf_counter() - started
print(f"Postings: {args.postings} {mode} in {elapsed:.1f} s = {args.postings / elapsed:.0f}/s; "
      f"p50 {pct(latencies, .5):.0f} ms, p95 {pct(latencies, .95):.0f} ms, p99 {pct(latencies, .99):.0f} ms")

customer = call("POST", f"{base}/customers", {"code": "PERF" + run.upper(), "name": "Baseline customer"}, token)[1]
invoices = []
for _ in range(args.invoices):
    started = time.perf_counter()
    draft = call("POST", f"{base}/sales-invoices", {"partyId": customer["id"], "date": "2026-06-01",
                                                    "lines": [{"accountId": accounts["4200"], "description": "Service", "quantity": 1, "unitPrice": 1000}]}, token)[1]
    call("POST", f"{base}/sales-invoices/{draft['id']}/post", {}, token)
    invoices.append((time.perf_counter() - started) * 1000)
print(f"Sales invoice create and post: p50 {pct(invoices, .5):.0f} ms, p95 {pct(invoices, .95):.0f} ms")

for name, path in [
    ("Trial balance", "/reports/trial-balance?asOf=2026-12-31"),
    ("Profit and loss", "/reports/profit-and-loss?from=2026-01-01&to=2026-12-31"),
    ("Balance sheet", "/reports/balance-sheet?asOf=2026-12-31"),
    ("Cash flow statement", "/reports/cash-flow?from=2026-01-01&to=2026-12-31"),
    ("Receivables ageing", "/receivables/ageing?asOf=2026-12-31"),
    ("Payables ageing", "/payables/ageing?asOf=2026-12-31"),
    ("Receivables to ledger reconciliation", "/receivables/reconciliation?asOf=2026-12-31"),
    ("VAT return, one month", "/tax/vat-return?from=2026-06-01&to=2026-06-30"),
    ("Project profitability", "/reports/project-profitability?to=2026-12-31"),
    ("Account ledger, one month", f"/accounts/{accounts['1110']}/ledger?from=2026-06-01&to=2026-06-30"),
    ("Account ledger, full year", f"/accounts/{accounts['1110']}/ledger?from=2026-01-01&to=2026-12-31"),
]:
    runs = sorted(call("GET", base + path, None, token)[0] for _ in range(args.runs))
    print(f"{name}: median {runs[len(runs) // 2]:.0f} ms, worst {runs[-1]:.0f} ms", flush=True)
