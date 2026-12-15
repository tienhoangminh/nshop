# Copilot Instructions for nShop

nShop is a .NET 8 e-commerce backend with two independent bounded contexts:

- **Catalog**: event sourcing with EventStoreDB, a relay to Kafka, and projections into MongoDB, Elasticsearch, and Redis.
- **Inventory**: PostgreSQL with EF Core, pessimistic locks, idempotency, and a transactional outbox.

Services expose gRPC APIs to clients, and Aspire orchestrates them locally. Catalog and Inventory do not call each other
in this repository (no in-repo consumers of `catalog`/`inventory.events`; KL-27).

## Navigation strategy (follow in order)

1. **Start at the index:** `docs/knowledge-base/ai/README.md`. Its routing tables map tasks and keywords to documents.
2. **Identify the subsystem**: catalog-write, catalog-relay, catalog-projection, or inventory. Shared topics are messaging, data stores, configuration, and cross-cutting.
3. **Read only those documents** (usually 1–3). Do not load the whole knowledge base.
4. **Verify in source.** Every document cites `path:line` relative to the repository root. Open those files and confirm the
   behavior before relying on it, because the code may have changed since the document's `Last verified` date.
5. **Expand only when needed.** Search the source tree only if the documents do not cover the question, or if verification fails.

For bugs, check `docs/knowledge-base/ai/known-limitations.md` (IDs `KL-xx`) and `investigation-playbooks.md` first.
For impact analysis and reviews, use `docs/knowledge-base/ai/change-impact-guide.md`.
For design rationale, trade-offs, and alternatives, use the learning index at `docs/knowledge-base/learning/README.md`.

## Rules

- Do not present a knowledge-base claim as fact without verifying it in code. Use the evidence vocabulary in `docs/knowledge-base/learning/README.md` (Observed, Inference, External, Test-asserted, Test-confirmed, Runtime-confirmed, Assessment, Recommendation, Unverified); document Verified is not learner mastery or production readiness. Primary Vietnamese learning path: `docs/knowledge-base/vi/README.md`; validate Mermaid diagrams with the repository diagram validator/instructions, not by reading source text alone.
- Treat the open questions in `docs/knowledge-base/PROGRESS.md` as unresolved. Do not invent answers. Preserve historical vs current/latest recorded execution evidence separately, and take A4 decision statuses only from the canonical decision register/V1 baseline without promoting Pending/Proposed/Deferred/Production blockers.
- Persisted contracts: Catalog domain event type names (the CLR `FullName` in `nShop.Catalog.DomainEvents`) are stored in
  EventStoreDB. Never rename or move them without a migration plan.
- `ProductUpdatedEvent` inherits from `ProductCreatedEvent`. Order `is`/`switch` checks from most derived to least derived.
- Every messaging hop is at-least-once. New consumers and projections must be idempotent.
- Inventory: take the tenant only from the authenticated `tenant_id` claim. Take the balance advisory lock before `FOR UPDATE`, and lock multiple balances in a deterministic order.
- Relay operations (start positions, replay, deleting groups) are governed by `Apis/Catalog/CATALOG-RELAY-OPERATIONS.md`.
- Tests: xUnit. Integration tests need Docker (Testcontainers). See `docs/knowledge-base/ai/build-test-run.md`.

## Keeping the knowledge base current

When a change touches a path listed in `docs/knowledge-base/ai/change-impact-guide.md`, update the knowledge-base
documents listed for that path in the same change. Refresh their `Last verified` date, and add new limitations to
`known-limitations.md` with the next free `KL-xx` ID. Never reuse a retired ID.
