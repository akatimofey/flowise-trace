# Flowise Trace: architecture and API contract

Version 0.1.0 · C# / .NET 10 / WPF · self-contained single-file `win-x64`.
Production dependency: `System.Security.Cryptography.ProtectedData` (DPAPI). Tests: xUnit v3.

## Projects

| Project | Role |
|---|---|
| `src/FlowiseTrace.Core` | No UI. HTTP client, retry policy, ID/URL parsing, JSON normalization, file store, single and batch exporters, connection check, settings + DPAPI. |
| `src/FlowiseTrace.App` | WPF shell (`FlowiseTrace.exe`, released as `FlowiseTrace-win-x64.exe`): main window, Settings, About, prompts, light/dark theme following Windows, minimal MVVM. |
| `tests/FlowiseTrace.Tests` | Unit and integration tests against an in-memory fake Flowise. Synthetic fixtures only. |

## Flow

```
Single:  EnsureWritable → GET detail (retry) → normalize → check id → resolve agentflow name → save file
Batch:   EnsureWritable → list ids (filtered, paged) → GET details ×3 in parallel (retry) → normalize → check id/agentflow → save NNN_{id}.json
```

Exporters run off the UI thread; the UI only shows progress and results. Cancellation stops requests immediately;
already saved files are kept and temporary files are removed.

## Flowise API contract

Verified against the Flowise source (upstream revision `9291856d1ea4a4ceea9f8fef8ce14f4f6c81e8eb`). Only these
read-only requests are made:

| Request | Used for |
|---|---|
| `GET {base}/api/v1/executions/{executionId}` | Single export; batch details. |
| `GET {base}/api/v1/executions?agentflowId={id}&page={n}&limit={≤50}` | Batch listing; Connect with the Settings test agentflow (`limit=1`); agentflow name for single files (`limit=1`). |

An unfiltered listing is never requested. No other network requests are made: no telemetry, no update checks. The
About dialog shows static data; its GitHub and LinkedIn links are handed to the default browser only when clicked, and
only these two fixed addresses are accepted (`AppInfo.IsExternalLink`).

- **Headers**: `Authorization: Bearer {credential}`, `x-api-key: {credential}`, `Accept: application/json`,
  `User-Agent: FlowiseTrace/0.1.0`. No cookies, no browser sessions.
- **Detail response**: execution entity (`id`, `executionData` as a JSON string, `state`, `agentflowId`, `sessionId`,
  `createdDate`, `updatedDate`, …). Current Flowise versions do not include the `agentflow` relation here.
- **Listing response**: `{ "data": [execution + agentflow relation], "total": n }`, ordered by `updatedDate DESC`.
- **Not found**: Flowise answers `500` with a "not found" message for an unknown execution ID; this is reported as
  "Execution not found". `404` on the listing means the API is not available at that Base URL.

### Agentflow name for single files

1. `agentflow.name` in the detail response, if present.
2. Otherwise `agentflow.name` of the newest execution of the same `agentflowId`, read with the filtered listing request
   above (`page=1&limit=1`, one attempt, no retries). The item must belong to the same agentflowId.
3. Otherwise the `agentflowId`. Without an `agentflowId` the file is named `{HH-mm-ss}_{executionId}.json`.

A failed lookup never prevents saving. The name is never derived from the execution content.

### Batch listing

`pageSize = min(50, N)`, request budget `ceil(N / pageSize) + 3`. IDs are de-duplicated. The listing stops at N IDs,
a short page, `page × pageSize ≥ total`, an identical repeated page, or two pages without new IDs. An item of another
agentflow stops the batch (`CrossAgentflow`). If the listing ends early, the result is marked incomplete.

### Errors and retries

- Timeout 90 s per request. Concurrency 3.
- Retried (at most 2 extra attempts, backoff 1 s / 3 s, `Retry-After` honored up to 30 s): `429`, `502`, `503`, `504`,
  transient network errors.
- Systemic errors stop a batch: `401`, `403`, redirects, DNS, TLS, connectivity, non-JSON (for example a sign-in
  page), missing API, cross-agentflow data. Per-execution errors (not found, malformed, ID mismatch) are counted as
  failures and the batch continues.
- Error messages never include response bodies, credentials or stack traces.

## JSON normalization

The detail response is parsed as a `JsonObject` (duplicate properties rejected, depth ≤ 1000). Only `executionData`
is touched: a string containing a JSON array or object is replaced in place by the parsed value, so property order is
preserved. Malformed or non-structured strings are kept unchanged with a warning. Nested strings are never
interpreted. Output: UTF-8 without BOM, indented, non-ASCII text unescaped, trailing newline.

## File store

- Root: `executions\` next to the executable (`Environment.ProcessPath`), checked for write access before any
  request.
- Single: `{yyyy-MM-dd}\single\{HH-mm-ss}_{agentflow}_{executionId}.json` using `createdDate` in local time
  (retrieval time if missing). Identical content already saved for the same execution, under the current or the older
  `{HH-mm-ss}_{executionId}.json` name, is reused; changed content gets the next `_vN`.
- Batch: `{yyyy-MM-dd}\{HH-mm-ss}_{agentflow}_{N}\{NNN}_{executionId}.json`. The folder is created on the first saved
  file (no empty folders) and made unique with `-2`, `-3`, ….
- Names: NFC, letters/digits/`-`/`_`/`.` kept, other characters become `-`, Windows reserved names prefixed with `_`,
  agentflow part ≤ 40 characters. Paths stay within 259 characters: the agentflow part is shortened, then omitted
  (single); a clear error is shown if even that does not fit.
- Writes are atomic: temporary file, flush to disk, move without overwrite. Paths are checked to stay inside the root.

## Settings

`%LOCALAPPDATA%\FlowiseTrace\settings.json`: Base URL, DPAPI-protected credential (CurrentUser, app-specific entropy),
last batch count, and the test agentflow (`TestAgentflowId` + the `TestAgentflowBaseUrl` it was verified against). A
saved configuration is shown as unverified until Connect or an export succeeds.

Settings dialog: Base URL, credential (show/hide), **Test Agentflow ID or URL** (UUID or canvas URL of the configured
Flowise, paste button), one status line, Connect / Save / Cancel. Connect validates the three fields; a missing or
invalid test agentflow is reported in the status line and focuses the field. No other windows are opened. Editing any
field clears the previous result. The test agentflow:

- is pre-filled with the saved ID when it belongs to the current Base URL, otherwise with a valid ID/URL of the same
  Flowise from the main window's batch field;
- is cleared while the Base URL points to another Flowise and restored when the original Base URL comes back;
- is saved on Save only after a successful Connect (the last verified ID stays while the Base URL is unchanged; an
  emptied field or a Base URL of another Flowise removes it); Cancel saves nothing;
- is used only by Connect and never limits Single or Batch exports.

## Single-file runtime notes

The EXE bundles the .NET runtime and WPF (compressed). Native libraries are extracted on first start to
`%TEMP%\.net\FlowiseTrace\…`; first start is therefore slower than later starts. No other files are written next to
the EXE except the `executions` folder.
