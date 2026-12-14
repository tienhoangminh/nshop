---
applyTo: "docs/knowledge-base/**"
---

# Knowledge-base authoring rules

- Each document starts with a metadata line: topic, components, `Last verified` date, status, and related documents.
- Cite source as `path:line` or `path:start-end`, relative to the repository root. Use `KL-xx` IDs instead of
  restating a limitation.
- Classify each claim as Observed, Inference, or Unverified. Never mark something Verified without checking the source.
- AI documents (`ai/`) answer "where is it and how does it work". Keep them dense. Put rationale, lessons, and
  alternatives in `learning/`.
- Do not duplicate content; link to the single source instead.
- After editing, update `docs/knowledge-base/PROGRESS.md`.
