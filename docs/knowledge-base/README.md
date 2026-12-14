# nShop Knowledge Base

> Topic: Knowledge Base entry point · Last verified: 2026-12-14 · Status: Verified (Phase 2)

This directory holds two interconnected knowledge bases for the nShop repository:

| Knowledge base | Question it answers | Location |
| --- | --- | --- |
| AI Knowledge Base | "Where is it, how does it work, what should I inspect?" | [ai/README.md](./ai/README.md) (**start here**) |
| Engineering Learning Knowledge Base | "Why does it work this way, what can I learn, how could it be improved?" | [learning/README.md](./learning/README.md) (Topic 01 complete) |

Other artifacts:

- [PROGRESS.md](./PROGRESS.md): status tracker, open questions, validation log, and backlog.
- [tools/](./tools/validate-kb.js): the link and citation validator, plus runtime verification harnesses.
- [RECONNAISSANCE.md](./RECONNAISSANCE.md): the Phase 1 report (a historical snapshot; corrections are noted at its top).

## Ground rules

1. The knowledge base is a navigation and understanding layer. It does not replace the source code.
   Verify current code before relying on a claim when accuracy matters.
2. Every claim is classified as one of the following:
   - **Observed**: verified in source.
   - **Inference**: supported by evidence but not stated explicitly in the code or docs.
   - **Assessment**: an engineering judgment.
   - **Recommendation**: a proposed change, not existing behavior.
   - **Unverified**: not checked against source.
3. Each document starts with a metadata line: topic, related components, source paths, last verified date, status,
   and related docs.
4. Status values are Not Started, Investigating, Drafted, Verified, and Needs Update.
