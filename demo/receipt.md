# ScopeReceipt

**Result:** PASS

- **Task:** Add a friendly Goodbye method to Greeting
- **Generated:** 2026-12-26 08:17:51 UTC+00:00
- **Tool:** ScopeReceipt 0.1.0 (schema 1)
- **Working tree stable during checks:** yes

## Repository

- **Branch:** `master`
- **HEAD:** `952e032643f7b7029d668f89dd483e80380804d8`
- **Base ref:** `HEAD`
- **Base commit:** `952e032643f7b7029d668f89dd483e80380804d8`
- **Worktree fingerprint before checks:** `sha256:65eea194db030fc22f7d6b602612ea44a85b163602d91d5c3fae60b9c7d8e73b`
- **Worktree fingerprint after checks:** `sha256:65eea194db030fc22f7d6b602612ea44a85b163602d91d5c3fae60b9c7d8e73b`
- **Excluded from fingerprint:** `artifacts/scopereceipt`

## Scope

**Status:** PASS

Allowed path patterns:

- `src/**`
- `tests/**`

Changed files (1):

- `src/Greeting.cs`

Out-of-scope files (0):

- _(none)_

## Checks

| Check | Status | Exit code | Duration |
|---|---|---:|---:|
| diff-check | PASS | 0 | 59 ms |
| greeting-smoke | PASS | 0 | 292 ms |

### diff-check

- **Command:** `["git", "diff", "--check"]`
- **Status:** pass
- **Exit code:** 0
- **Duration:** 59 ms
- **Started:** 2026-12-26 08:17:50.802 UTC+00:00

**stdout**

_(empty)_

**stderr**

_(empty)_


### greeting-smoke

- **Command:** `["powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", "tests/smoke.ps1"]`
- **Status:** pass
- **Exit code:** 0
- **Duration:** 292 ms
- **Started:** 2026-12-26 08:17:50.862 UTC+00:00

**stdout**

```text
smoke: Hello and Goodbye methods verified
```

**stderr**

_(empty)_


## Failures

- _(none)_

---

This receipt records observed local execution. It is not a cryptographic authenticity proof. Re-run the checks or `scopereceipt verify` before relying on it.
