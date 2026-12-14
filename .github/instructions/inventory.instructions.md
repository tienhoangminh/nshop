---
applyTo: "Apis/Inventory/**"
---

# Inventory-specific guidance

- Before editing, read `docs/knowledge-base/ai/services/inventory.md` and
  `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md`.
- Every mutation runs inside `IInventoryUnitOfWork.BeginTransactionAsync`. Acquire locks in this order:
  1. the operation or request advisory lock;
  2. the reservation row (`GetForUpdateAsync`), when the operation targets an existing reservation (Release, Fulfill);
  3. the balance advisory lock(s), in GUID order when there is more than one;
  4. the balance row(s) (`GetForUpdateAsync`).
  Mutate, save, and commit only at the end. Return early **without** committing.
- Mutations that callers retry need an idempotency key and an `OperationRequestFingerprint` that covers every semantic field.
- Integration events go through `IOutboxMessageRepository.AddAsync` in the same transaction. Register new event types
  in `InventoryIntegrationEventDeserializer` (unregistered types are quarantined). The outbox stores each event's
  `FullName`, so renaming or moving an event class quarantines pending rows of the old name.
- Quantities must satisfy `InventoryQuantity.IsValid` (scale ≤ 3, `numeric(18,3)`). Schema changes need an EF migration
  under `Persistence/Migrations/`.
