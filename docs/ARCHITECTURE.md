# Architecture

## Path of a transaction

```mermaid
sequenceDiagram
    participant P as Payment system
    participant A as API
    participant D as PostgreSQL
    participant W as Alert receiver

    P->>A: POST /api/v1/transactions/score
    A->>A: Validate, hash the IBAN
    A->>D: BEGIN, lock this customer
    A->>D: Already scored?
    A->>D: Read history (aggregates)
    A->>A: Rules + model = score, decision
    A->>D: INSERT transaction, alert, outbox
    A->>D: COMMIT
    A-->>P: approve / review / decline + reasons
    Note over A,W: later, in the background
    A->>W: Signed webhook, retried until accepted
```

## Alert workflow

```mermaid
stateDiagram-v2
    [*] --> Open: review or decline
    Open --> InReview: an analyst takes it
    InReview --> InReview: another analyst takes over
    InReview --> Closed: ConfirmedFraud
    InReview --> Closed: FalsePositive
    Closed --> [*]
```

A false positive makes the transaction part of the customer's normal profile. Confirmed fraud keeps it out.
`GET /api/v1/rules/performance` shows, from the same verdicts, how often each rule was right, so points can be tuned with
evidence.

## Decisions and their price

**Three projects, no separate application layer.** The rules are pure functions in `Domain`. There is one use case with
real logic (`ScoringService`), so another layer of interfaces with one implementation each would only add files.

**A lock per customer.** `pg_advisory_xact_lock` on a hash of the customer id, held until commit.
Price: transactions of one customer are scored one by one. Waiting is limited to two seconds, after which the caller
gets `503` with `Retry-After`. `BENEFICIARY_FAN_IN` counts across customers and is not covered by the lock: payments by
different customers in the same instant may be counted one payment late.

**History is computed when needed, not kept in a summary table.** There is nothing to get out of step, and a late or
corrected transaction is simply included. Price: up to eight small queries per request, each with its own index:

| Question | Index |
|---|---|
| Averages, active hours, last 24 hours, last location | `(customer_id, occurred_at desc)` |
| Known device? | `(customer_id, device_id)` where trusted |
| Known beneficiary? | `(customer_id, beneficiary_hash)` where trusted |
| Who else paid this account today? | `(beneficiary_hash, occurred_at)` |

**What happens when the service is down is the caller's choice.** It answers with an error or not at all; it never approves by
default. Whether to hold or allow payments meanwhile is a business decision.

**Outbox instead of calling the webhook directly.** A crash between "saved" and "sent" cannot lose an alert. Price:
delivery is *at least once*, so receivers should ignore an `X-Fraud-Event-Id` they have seen. The payload names no
customer, account or device.

**Logistic regression instead of a stronger model.** Every prediction can be explained by its largest factors, and the
service needs no ML runtime. With real data a gradient boosted model would probably find more; `FraudEngine` would not
have to change much.

## Security

| Topic | What is done |
|---|---|
| Access | API key per client; only SHA-256 hashes are configured; constant-time comparison; every endpoint is closed unless opened on purpose |
| Roles | `scorer` can only score, `analyst` reviews alerts, `admin` also manages the blocklist |
| Personal data | IBAN kept as HMAC-SHA256 plus masked form; request bodies are never logged |
| Input | Strict types, sizes and patterns; 32 KB body limit; rate limit per client |
| Audit | Append-only `alert_events`; blocklist removals keep who and when |
| Webhook | HTTPS only (plain HTTP just for localhost), HMAC signature over timestamp and body, no redirects |
| Container | No shell, non-root, read-only file system, no capabilities |
| Database | Migrations are a separate step (`--migrate`), so the service itself can run without schema rights |
| Dependencies | Lock files, central versions; a known vulnerability fails the build |

Decisions that affect people are explained by readable reasons, and flagged transactions reach a human reviewer. That
supports the right to object to purely automated decisions (KVKK article 11, GDPR article 22), but it is not legal advice
or a compliance claim.

## Configuration

Environment variables use `__` for nesting, for example `Rules__Velocity__MaxCount=8`.

| Setting | Meaning |
|---|---|
| `ConnectionStrings:Database` | PostgreSQL connection string |
| `Privacy:AccountHashKey` | Base64, at least 32 bytes. Changing it makes known accounts look new |
| `Auth:Clients:n:Name`, `Role`, `KeySha256` | Who may call the service |
| `Scoring:*` | Thresholds, time zone, model on or off |
| `Rules:<Rule>:*` | `Enabled`, `Points` and thresholds of each rule |
| `Webhook:Url`, `Webhook:Secret` | Where alerts go. Empty: they wait in the outbox |
| `RateLimit:PermitsPerSecond` | Per client, 200 by default |
