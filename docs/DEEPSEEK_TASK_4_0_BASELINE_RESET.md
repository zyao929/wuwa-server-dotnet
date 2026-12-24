# DeepSeek Task: Reset Project Target to Wuthering Waves 4.0 LIVE

**Task ID:** PROJECT-RESET-4.0-001  
**Target repository:** `zyao929/wuwa-server-dotnet`  
**Target branch:** `upgrade/wuwa-4.0-live`  
**Historical baseline:** 3.8 LIVE (preserve; do not overwrite)  
**New acceptance target:** 4.0 LIVE

## Direction

The project target is officially changed from **Wuthering Waves 3.8 LIVE** to **Wuthering Waves 4.0 LIVE**. Work only on the new branch `upgrade/wuwa-4.0-live`. Do not commit or push changes to `main`, and do not merge the 3.8 branch/PR automatically.

The 3.8 work is retained as historical baseline and comparison material. It is not the final acceptance target.

## First assignment: evidence-based 4.0 baseline and delta audit

Do not begin broad Proto regeneration or large-scale business-code edits yet. First deliver an evidence-backed report that establishes:

1. **4.0 client/version evidence:** identify the exact 4.0 LIVE client/build used, its source, version markers, hashes, and any uncertainty. Do not treat a beta/test build or version label alone as LIVE proof.
2. **Protocol source acquisition:** locate and extract actual 4.0 protocol definitions/source (including relevant Protocol.js/NetDefine.js or equivalent). Record extraction commands, input hashes, output hashes, and reproducibility steps.
3. **3.8 → 4.0 delta:** compare Request/Response/Notify/Push mappings, message/type definitions, fields, enums, and relevant protocol semantics. Categorize each item as added, removed, changed, unchanged, or unresolved. Cite concrete source locations and hashes.
4. **Core client flow impact:** prioritize login/session, player initialization, character roster, inventory/items, mail, quests, and persistence-related flows. Identify which existing server handlers/contracts are affected by 4.0 changes.
5. **Server status:** distinguish protocol coverage from actual implemented behavior. For each priority flow, report handler status, state mutation, persistence, error handling, test coverage, and what is still only generic skeleton/hardcoded/mock behavior.
6. **Recommended next development slices:** propose small, dependency-aware, measurable 4.0 LIVE server tasks. Each task must define user-visible/server-observable behavior, files likely to change, test and acceptance criteria, blockers, and estimated effort.
7. **Validation:** run only relevant reproducible checks; record exact commands and actual outputs. Do not report tests/builds as passed unless run.

## Strict acceptance rules

- No Proto-count-only deliverable; protocol inventory is evidence/support work, not server functionality.
- No invented mappings, guessed field meanings, or unmarked assumptions. Label uncertain semantics and explain the evidence needed to resolve them.
- Do not mix 4.0 beta/test evidence with 4.0 LIVE. If the exact LIVE source is unavailable, stop and report the blocker rather than silently substituting.
- Do not alter existing business behavior or perform broad refactors during this baseline audit.
- Do not claim “4.0 server support” merely because Proto files compile or handlers register.
- Measure progress by new, reproducible server behavior and independently verifiable acceptance.
- Preserve the 3.8 baseline and its history.
- **Budget:** before any substantial research or implementation beyond a brief initial reconnaissance, report the expected cost/effort and ask the project owner for approval. No open-ended spend.

## Deliverables

Create a concise, clean report under `docs/` on this branch, with:
- evidence table (source, version/build, hash, confidence);
- protocol delta summary and unresolved list;
- core-flow impact matrix;
- current server behavior audit with code references;
- reproducible validation commands/results;
- 3–5 prioritized implementation tasks with acceptance criteria;
- effort/cost estimate and explicit stop conditions.

Submit the report for independent review. Do not self-declare acceptance or merge to `main`.

## Immediate response required

First reply with:
- confirmation you are operating on `upgrade/wuwa-4.0-live`;
- whether exact 4.0 LIVE protocol evidence is available;
- source/build identifiers and hashes you can currently verify;
- estimated cost/effort for the audit;
- any blocker.

Wait for approval before expanding scope.
