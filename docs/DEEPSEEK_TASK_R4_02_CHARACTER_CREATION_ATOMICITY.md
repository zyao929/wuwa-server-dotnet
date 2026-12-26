# DeepSeek Task — R4-02 Atomic Character Creation

## Highest rule: restore Wuthering Waves 4.0 LIVE official-server behavior

The project goal is faithful 4.0 LIVE behavior, not merely a server that starts or compiles. Reuse mature 3.8 behavior and storage code wherever the semantics are unchanged. Do not rewrite existing mechanisms without evidence that they are unsuitable.

## Context and confirmed boundary

R4-01 Save-failure handling was independently accepted within its scoped tests. It does **not** establish atomic character creation.

In the current 4.0 flow, handler 101 calls `PlayerStore.Create(accountId, name, sex)`, which registers player/name/account indexes, persists the base player and advances/persists next ID; then handler 101 adds starter role/items/weapon and performs a second Save. If the final Save fails, R4-01 restores the in-memory player snapshot, but the base player record and account/name indexes may remain. A crash between these stages can similarly leave an incomplete character.

## Objective

Make character creation (handler 101) atomic from the server's persisted and observable state: either the complete new character (base player + starter role/items/weapons + required indexes/ID allocation) is committed, or no partially-created character is discoverable or persisted as a valid account character.

## Mandatory first action: reuse audit

Before implementation, inspect the 3.8 `main` branch and the current 4.0 branch for existing mature save/transaction/rollback patterns, including Store and character-creation logic. Record:
- exact files and methods reviewed;
- which 3.8 mechanism can be reused unchanged or adapted;
- evidence-backed reason for any new mechanism.
Do not replace or redesign the general PlayerStore persistence model unnecessarily.

## Strict scope

- Only atomicity and failure recovery for 4.0 handler 101 / character creation, plus directly required Store APIs and focused tests.
- Do not modify handler 105, 15964, token/reconnect, other business features, protocol definitions, configs, or unrelated findings.
- Do not modify `main`; work only on `upgrade/wuwa-4.0-live`.
- Do not alter the R4-01 audit result or claim it covers R4-02.
- Do not introduce guessed official-server behavior. The goal here is storage integrity; response behavior should preserve the established 4.0 contract except when returning the existing save/create failure response.

## Required implementation properties

1. Avoid publishing player/account/name indexes until the fully initialized character save has successfully committed, or provide a proven rollback/recovery mechanism that yields the same atomic outcome.
2. Avoid leaving a valid discoverable base-player save after a failure in starter grants or final persistence.
3. Ensure name uniqueness and one-character-per-account checks remain protected against concurrent create requests (use appropriate Store locking).
4. Ensure player ID allocation is safe on failure and restart; gaps may be acceptable only if explicitly documented and cannot cause collisions or ID reuse against existing saves.
5. Use the existing atomic file-write pattern where applicable (temp file + atomic rename). Address cleanup/recovery of temporary files.
6. If an operation fails after any durable mutation, rollback/recovery must restore a consistent state across player file, indexes, and ID allocator. Do not rely solely on restoring a JsonObject snapshot while leaving durable records/indexes behind.
7. Keep the existing starter grant values unchanged in this task; they are not being audited for 4.0 official correctness here.

## Required failure-injection tests

Add deterministic tests through the real Store/handler path, covering at minimum:
- failure before the new player file is committed;
- failure during/at the fully initialized player save/commit;
- failure in any index/ID metadata persistence that the chosen design makes durable;
- simulated interruption/restart after the failure: a new PlayerStore instance must not discover an incomplete account character or corrupt/duplicate IDs;
- successful creation: one complete player with starter role/items/weapon is persisted and discoverable;
- duplicate name and duplicate account protection, including concurrent attempts if the Store design permits concurrency.

For each failure case, assert on disk **and** in-memory/index lookups: no partial character, no misleading account/name mapping, and no ID collision. Tests must fail against the pre-fix behavior and pass after the fix. State which test proves this.

## Validation commands and evidence

Run the focused self-test explicitly (including `WUWA_SELFTEST_V4=1` if the project uses that entry point), then run the repository's relevant build/test commands. Provide:
- tested commit SHA and branch;
- exact commands, environment/runtime details;
- raw complete logs and exit codes;
- per-test PASS/FAIL matrix;
- build warnings/errors;
- files changed and concise design explanation;
- 3.8 reuse audit findings (file/method references);
- known limitations or any test that could not be executed.

Do not report success based only on compilation or a generic CI green status.

## Acceptance gate

This task is not accepted until independent review confirms:
- the complete create operation has an atomic persisted/discoverable outcome;
- failure-injection and restart tests substantiate the claim;
- no unrelated scope was changed;
- 3.8 reuse was considered and documented with concrete code evidence.

Do not merge into `main`.