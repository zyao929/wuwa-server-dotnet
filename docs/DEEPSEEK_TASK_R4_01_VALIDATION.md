# DeepSeek Task — R4-01 Runtime Validation

## Objective

Independently establish whether commit `7f09aa0079e05a7b95911e295961d2662ece2abc` actually passes the R4-01 save-failure tests. This is a validation task, not a feature-development task.

## First principle: restore Wuthering Waves 4.0 LIVE official-server behavior

All work must be judged against verified target-server behavior. A successful build, a green generic CI workflow, or test code that was not executed is not acceptance evidence.

## Scope (strict)

- Validate only R4-01 changes for handlers 101 (CreateCharacter), 105 (EnterGame), and 15964 (ItemUse).
- Do not implement R4-02 character-creation atomicity in this task.
- Do not modify unrelated handlers, protocol definitions, configs, audit documents, or `main`.
- If a test fails, report the exact failure first. Make a minimal scoped correction only if necessary, then rerun the complete validation and document both the original failure and final result.

## Required execution

1. Checkout branch `upgrade/wuwa-4.0-live` at the exact R4-01 commit under review (or the task branch's current commit if a minimal fix is made).
2. Record environment evidence: commit SHA, `dotnet --info`, OS/runtime details.
3. Run:
   ```bash
   dotnet restore ./WuwaServer.csproj
   dotnet build ./WuwaServer.csproj --configuration Release --no-restore
   WUWA_SELFTEST_V4=1 dotnet run --project ./WuwaServer.csproj --configuration Release --no-build
   ```
   On Windows PowerShell, set the environment variable using PowerShell syntax before invoking `dotnet run`.
4. Capture the full console output and process exit code. The required proof is the explicit `[v4-selftest] PASS` summary with `failed=0` and exit code 0. If it does not appear, the self-test was not demonstrated as executed.
5. Confirm the R4-01 failure-injection checks specifically execute for all three handlers:
   - 105: save failure response, no InGame transition/push, lastLoginAt restored, in-memory player equals disk.
   - 15964: save failure response, no success push, item count restored, in-memory player equals disk.
   - 101: final-save failure response, no successful session/player response, starter grants rolled back, in-memory base player equals disk.
6. Attach or commit the raw validation log (do not provide only a summary). State each test's PASS/FAIL explicitly.

## Deliverable

Provide:
- exact tested commit SHA;
- commands actually executed;
- environment details;
- full raw self-test output and exit code;
- explicit per-handler R4-01 assertion results;
- build warnings/errors;
- any failure and its root cause.

Do not claim R4-01 is accepted. Independent reviewer will decide acceptance after examining the evidence.

## Acceptance gate

This task is complete only when the runtime self-test execution is evidenced and all R4-01 assertions pass. CI build success alone is insufficient.
