# Fraud Alert Service

[![CI](https://github.com/Oguzhancilesiz/fraud-alert-service/actions/workflows/ci.yml/badge.svg)](https://github.com/Oguzhancilesiz/fraud-alert-service/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10_LTS-512BD4)
![PostgreSQL 17](https://img.shields.io/badge/PostgreSQL-17-4169E1)
[![MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**[Türkçe](README.tr.md)**

A service that looks at a bank transaction before it goes through and answers **approve**, **review** or **decline**,
with the reasons. Suspicious transactions become alerts that an analyst takes, investigates and closes.

> Portfolio project. All data is synthetic: no real customer, account or transaction was used, and no bank is involved.

## What it does

A customer who usually spends about 1,600 TRY during the day sends 45,000 TRY at 03:12, from a new phone, to a new
account:

```json
{
  "decision": "Decline",
  "score": 80,
  "signals": [
    { "code": "AMOUNT_ANOMALY",  "points": 30, "reason": "Amount is 27.9x the customer's 90-day average." },
    { "code": "NEW_DEVICE",      "points": 20, "reason": "First transaction from this device." },
    { "code": "NEW_BENEFICIARY", "points": 15, "reason": "First transfer to this beneficiary, and the amount is large." },
    { "code": "UNUSUAL_HOUR",    "points": 15, "reason": "Customer is rarely active around 03:00 (0.0% of past activity)." }
  ],
  "modelProbability": 0.77,
  "alertId": "01a2bd49-acfd-72fe-82a8-45a6fc79ef81"
}
```

No single reason was enough. Together they were, and each point can be explained.

| Rule | Looks for | Points |
|---|---|---|
| `BLOCKLIST` | Blocked device or account | 100 |
| `IMPOSSIBLE_TRAVEL` | Two places too far apart for the time between them | 45 |
| `CARD_TESTING` | Several tiny purchases, then a large one | 45 |
| `STRUCTURING` | Repeated transfers kept just under a limit | 45 |
| `BENEFICIARY_FAN_IN` | Many customers paying one account in a day (mule account) | 45 |
| `VELOCITY` | Too many transactions in a few minutes | 40 |
| `AMOUNT_ANOMALY` | Far above the customer's own average | 30 |
| `NEW_DEVICE`, `NEW_BENEFICIARY`, `UNUSUAL_HOUR` | Changes in habits | 20, 15, 15 |
| `HIGH_RISK_MERCHANT` | Merchant categories with more fraud | 10 |
| `MODEL` | Optional machine learning signal | 25 |

40 points means review, 80 means decline. Every threshold is configuration, checked at startup.

## Try it

Needs Docker. Random keys are created on your machine; none are in this repository.

```bash
./scripts/demo.sh              # starts everything, prints your keys; API reference at http://localhost:8080/docs
./scripts/demo.sh --simulate   # also sends about 5,700 synthetic transactions (needs the .NET 10 SDK)
```

Tests (Docker needed, they start a real PostgreSQL):

```bash
dotnet test
```

## Decisions worth a look

- **The same transaction is never scored twice.** A retry with the same id gets the first answer. The same id with
  different content gets `409`. A unique index guards this, not only application code.
- **Parallel payments see each other.** Twelve payments sent at the same instant would each read an empty history and
  all pass the velocity limit. A PostgreSQL advisory lock per customer prevents that, without making other customers wait.
- **A fraudster cannot train the profile.** Only approved transactions, or ones an analyst cleared, count as "normal".
- **The model can support a decision but never make one.** Its points are below the review limit, and the service
  refuses to start with a configuration that breaks this. So there is a readable rule behind every alert.
- **The model is a small JSON file.** Logistic regression trained with ML.NET; you can read every weight and see it
  change in a pull request. A test checks that training (in memory) and serving (SQL) compute the same history.
- **Account numbers are not stored.** Only a keyed hash (HMAC-SHA256) and a masked form. Logs carry only the
  transaction id.
- **The audit trail is append-only.** A database trigger rejects updates, deletes and truncation. Two analysts cannot
  take the same alert.
- **Alerts are not lost.** The notification is saved in the same database transaction as the alert (outbox), then sent
  as a signed webhook with retries.

More in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Results on synthetic data

167,014 transactions the model had not seen, 767 of them fraudulent:

| | Rules only | Rules and model |
|---|---|---|
| Fraudulent transactions flagged | 68.1% | 70.1% |
| Alerts that were really fraud | 79.6% | 79.9% |
| Normal transactions flagged | 0.08% | 0.08% |
| Attacks noticed at least once | 207 of 207 | 207 of 207 |

Please read these with care: the same person wrote the fraud scenarios and the rules, so they show that the pieces work
together, not how the service would do at a bank. The model adds little here for the same reason.
Details per scenario: [docs/EVALUATION.md](docs/EVALUATION.md).

Response time in the Docker demo, one request at a time on a cloud machine: median 4.9 ms, p95 7.7 ms, p99 9.6 ms.
This is not a load test.

## Structure

```
src/FraudAlert.Domain           Rules, scoring, alert workflow. No I/O, no framework.
src/FraudAlert.Infrastructure   PostgreSQL (EF Core), history queries, outbox, account hashing.
src/FraudAlert.Api              HTTP endpoints, authentication, validation.
tools/FraudAlert.Simulator      Synthetic bank, model training, evaluation.
tests/                          Unit tests and integration tests on a real PostgreSQL.
```

## What is missing for production

- Sign-in through the bank's identity provider (OIDC) instead of API keys.
- A real model trained and monitored on labelled bank data, with a check for drift.
- Currencies other than TRY.
- Retention and deletion of old transactions, and partitioning of the table.
- An allowlist for accounts that many people pay for good reasons, such as utilities.
- A load test.

## License

[MIT](LICENSE)
