---
applyTo: "docs/knowledge-base/**"
---

# Knowledge-base authoring rules

- Each document starts with a metadata line: topic, components, `Last verified` date, status, and related documents.
- Cite source as `path:line` or `path:start-end`, relative to the repository root. Use `KL-xx` IDs instead of
  restating a limitation.
- Primary Vietnamese learning path: `docs/knowledge-base/vi/` (start at `vi/README.md`); architecture map and roadmap
  are authoritative for current learning order. Keep English `ai/` and `learning/` dossiers as reference/history.
- Classify each claim using the full vocabulary in `docs/knowledge-base/learning/README.md` (Observed, Inference,
  External, Test-asserted, Test-confirmed, Runtime-confirmed, Assessment, Recommendation, Unverified). Never mark
  something Verified without checking its stated evidence. Document Verified is not learner mastery or production
  readiness. Keep `Test-asserted` distinct from actually executed/Runtime-verified evidence.
- Preserve historical execution records separately from current/latest recorded evidence. Do not claim a test/build/
  harness was rerun unless it actually was.
- A4 decision statuses (Approved/Pending/Proposed/Deferred and Production blockers) are authoritative only in
  `docs/knowledge-base/A4-3B-3.3-Decision-Register.md` and the V1 baseline. Do not promote, resolve, or silently change
  them while editing KB text.
- AI documents (`ai/`) answer "where is it and how does it work". Keep them dense. Put rationale, lessons, and
  alternatives in `learning/`.
- Do not duplicate content; link to the single source instead.
- Update navigation/prerequisite metadata when adding or reordering learning topics, using
  `docs/knowledge-base/learning/README.md` as the current graph/order authority.
- Validate links/anchors/citations with `node docs/knowledge-base/tools/validate-kb.js` after edits (unless execution is
  separately restricted), and update `docs/knowledge-base/PROGRESS.md`.
- Validate every Mermaid diagram with an actual parser/renderer, not only source inspection: follow
  `docs/knowledge-base/vi/maintenance-and-validation.md` and `docs/knowledge-base/tools/validate-diagrams.mjs`.
  Rendering success does not prove technical correctness; also compare with source/decision records and label current
  vs Proposed clearly.
- Preserve unrelated user work and pre-existing historical/audit files; do not modify application source or A4
  decision statuses as part of KB edits; do not stage/commit unless explicitly requested.
