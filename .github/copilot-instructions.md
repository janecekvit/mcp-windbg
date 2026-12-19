# Code review instructions for mcp-windbg

C# (.NET 11) MCP server and REST API that analyses Windows memory dumps through cdb.exe.
It runs untrusted dumps and debugger commands from MCP clients: review for security first.
Flag these as blocking:

## Security (always blocking)

- **cdb command injection**: user text must reach cdb.exe only through
  `SessionManagerService.ExecuteCommandAsync`, which applies `CdbCommandPolicy` (single line, no
  `q`/`qq`; each `;` statement must start with an allowlisted read-only command; aliases, nested
  command blocks, script files and providers refused anywhere). Block widening the allowlist with a
  command that writes, loads, or runs other command text. Block new paths that send user or
  tool-argument text to cdb without that policy, or that build a command line by string
  concatenation (`CdbProcessManager.CreateStartInfo` must use `ProcessStartInfo.ArgumentList`).
- **cdb.exe process**: no inherited environment beyond `InheritedEnvironmentVariables` plus
  `Debugger:CdbEnvironmentVariables`, and the job object assigned before the first command.
- **New endpoint or MCP tool** without `[Authorize(Policy = DumpPolicies.Read|Analyze|Admin)]`, or
  taking a session or job id without `EnsureSessionAccess` / `CanAccessJob`.
- **Caller identity** in an MCP tool taken from `IHttpContextAccessor` or a `RequestContext`
  parameter instead of `McpCallerContext`. With authentication on, a missing principal must be
  `Caller.Unidentified`, never unrestricted; without it, a stateful MCP session owns what it creates.
- **Dump and file paths** not checked by `DumpPathPolicy` (`Security:AllowedDumpDirectories`);
  client symbol values not validated by `SymbolInputValidator`; symbol locations from tool arguments
  not limited by `SymbolLocationPolicy` (`Debugger:AllowedSymbolLocations`).
- **Minidump parsing** (`Infrastructure/Minidump/`): every offset, size and count read from the file
  must be bounds-checked; malformed input raises `InvalidDataException`, never an out-of-range read,
  unbounded allocation or endless loop.
- Secrets or API keys in code, logs or tests; the API key compared in constant time.
- Links to Claude sessions (`claude.ai/code/session_…`) or other private URLs anywhere in the
  change, its commit messages or the pull request description; `Co-Authored-By:` trailers or
  "Generated with/by" lines naming an AI assistant.

## Workflows (`.github/workflows/`)

- Every `uses:` pinned to a full commit SHA with the release in a comment (`@<sha> # vX.Y.Z`).
- `persist-credentials: false` on checkout; top-level `permissions: contents: read`, with extra
  job permissions only where needed and commented.
- No `${{ }}` expansion inside `run:` scripts; pass values through `env:`.

## Correctness

- Services throw specific exceptions (`FileNotFoundException`, `ArgumentException`,
  `InvalidOperationException`); controllers map them to 400/404/500. No boolean error returns.
- MCP clients see a failure's message only through `McpException` (`ToolErrors`): client errors
  keep their reason, unexpected ones stay generic. Never put internals in a client-visible message.
- cdb commands go through the per-session semaphore (one at a time per session).
- Every long operation is a job (`JobManagerService.CreateJob`), never a blocking call.
- A component, boundary or connection change updates the Mermaid flowchart in `README.md`
  (no D2, ASCII art or images).
- The flowchart sets no theme (follows GitHub light/dark): saturated nodes with white text,
  translucent `#RRGGBBAA` boundaries, edges `#8B949E`, never `fontFamily`; sequence diagrams
  keep the default theme.

## Tests

- Behaviour changes need tests; a security check needs a test that the refused case is refused.
- Never skip, disable or quarantine a test to make CI pass.

Do not block on style the analyzers catch or on naming. Comments, names and logs are in English.
