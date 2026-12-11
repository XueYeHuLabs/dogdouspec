# Mutation Operations Reference

DogdouSpec enforces single-source-of-truth document integrity through structured, schema-validated mutations. Direct file editing of `.dogdouspec/*.xml` is prohibited.

## Mutation Decision Matrix

| Operation | Command | Primary Use Case | Concurrency & Idempotency |
| :--- | :--- | :--- | :--- |
| **Task Update** | `dogdouspec task update` | Task state machine transitions (`start`, `verify`, `complete`, etc.), acceptance criteria updates, context snapshots, active record resolution, and appending execution records. Supports `--revision latest` opt-in. | Single-document atomic commit. Persists durable `operation_id` receipts. Replays are deeply verified for idempotent success. Execution transitions fail closed when iteration is `replanning`. |
| **Task Record** | `dogdouspec task record` | Appending structured records (`discussion`, `finding`, `verification`, `completion`, `decision`) directly to a task without manual XML files. | Single-document atomic commit to `tasks.xml`. Auto-resolves revision. Monotonic timestamp verification. |
| **Backlog Record** | `dogdouspec backlog record` | Optional progress/follow-up summaries and checks, including on closed items; leaves lifecycle status unchanged. Read recent history with `backlog records --id <ID> --last 5`. | Revision-checked append to existing `backlog.xml` records. Reuse operation identity for retries; reads do not acquire the writer lock or invoke recovery. |
| **Task Review** | `dogdouspec task review` | Structured approval or changes-requested submission for a Task with `review required="true"`. | Approval actor must differ from immutable Task `@agent` attribution. Changes requested creates an active finding and returns the Task to `in-progress`. Separation is provenance, not authenticated identity. |
| **Review Note and Discovery** | `dogdouspec task review record`, `status`, `records` | Record an actual review with required summary and optional actor/result; inspect factual status and recent history with labeled sources. | Notes append informational discussions using existing XML, in any task state. Results do not decide lifecycle or supply formal approval. Writes support dry-run and revision/replay identity; readers never invoke recovery. |
| **Task Add** | `dogdouspec task add` | Appending a new pending task referencing an existing requirement in `spec.xml`. Supports `--revision latest` opt-in. | Single-document atomic commit. Revision-checked. Verified origin reference. Durable `operation_id` stamping. |
| **Task Quick** | `dogdouspec task quick` | Compact bounded work intended to execute now. Inputs expand to a normal Task; no second task type or file exists. | `--start` creates the final in-progress Task, start history, and receipt in exactly one `tasks.xml` revision. `--dry-run` writes nothing. |
| **Task Revise** | `dogdouspec task revise` | Elaborating constraints, dependencies, acceptance criteria, or scope on active/pending tasks. A started task cannot replace rationale and may only expand scope. Rejects terminal tasks (`TASK_IMMUTABLE`). | Single-document atomic commit. Revision-checked. Durable `operation_id` stamping. |
| **Task Split** | `dogdouspec task split` | Transitioning a parent task to a terminal disposition (`superseded`/`transferred`/`cancelled`) and atomically adding 2+ pending subtasks. Supports `--revision latest` opt-in. | Single-document atomic commit. Revision-checked. Durable `operation_id` stamping. |
| **Task Block** | `dogdouspec task block` | Transitioning an active task to `blocked` (or recording a blocker finding without state change via `--record-only`) and recording kind, owner, and target recheck timestamp. | Single-document atomic commit to `tasks.xml`. Revision-checked. Appends finding record with `blocker-*` index terms. |
| **Task Resume** | `dogdouspec task resume` | Resolving active blocker findings and transitioning a blocked task back to `in-progress`. | Single-document atomic commit to `tasks.xml`. Revision-checked. Fails closed if other active blockers remain, upstream dependencies are unmet, origin requirements are not approved, or iteration is in `replanning`. |
| **Requirement Propose** | `dogdouspec requirement propose` | Proposing a new requirement with `status="proposed"`. Rejects non-proposed statuses (`OWNER_DECISION_REQUIRED`). | Single-document atomic commit to `spec.xml`. Revision-checked. Durable `operation_id` stamping. |
| **Change Propose** | `dogdouspec change propose` | Attaching one or more active finding receipts to tasks, freezing target tasks to `blocked`, and proposing requirements across documents. | 2-document atomic commit (`spec.xml` + `tasks.xml`). Requires `active` iteration status. Immediate identical replay is durable; later revision drift is rejected. |
| **Change Apply** | `dogdouspec change apply` | Resolving active findings, setting one or more terminal task dispositions, and adding successor tasks during `status="replanning"`. | Recovery-backed atomic commit to `tasks.xml`; unresolved findings prevent disposition, per-owner operation IDs preserve the primary request receipt, and immediate identical replay is durable. Explicit recovery of legacy stranded findings preserves terminal task metadata. |
| **Task Transfer** | `dogdouspec task transfer --iteration FROM --task ID --to-iteration TO --expected-revision N --expected-to-revision M --successor-title TITLE --summary REASON` | Transfer work to a pending successor in another iteration, optionally with `--carry-findings`. | Atomic two-document commit with revision locks and handoff citations. Original active findings become superseded only when carried as active successor findings. |
| **Generic Append** | `dogdouspec append` | Appending a single valid child element to a managed document container (e.g. adding knowledge entries or backlog items). | Single-document atomic commit. Revision-checked. Performs identity-based deduplication for elements with unique `@id`. |
| **Iteration Constraint Add** | `dogdouspec iteration constraint add` | Adding an iteration-wide technical rule to `spec.xml`; optional `kind` is an open token, e.g. `environment` or `configuration`. | Single-document atomic commit to `spec.xml`. Uses `--expected-spec-revision`. Automatically projected into `task context` for all iteration tasks with `scope="iteration"`. |
| **Iteration Constraint Remove** | `dogdouspec iteration constraint remove` | Removing an iteration-level constraint from `spec.xml`. | Single-document atomic commit to `spec.xml`. Revision-checked. Removes empty `<constraints>` wrapper when all constraints are deleted. |
| **Transaction Apply** | `dogdouspec transaction apply` | Low-level multi-document escape hatch, structural replacements, batch initialization. Supports `--revision latest` opt-in. | Multi-document staged publish with crash recovery. Correlated by `operation_id`. Non-durable (no separate business receipt container); stale retry conflicts if revision advanced. |
| **Iteration Confirm** | `dogdouspec iteration confirm` | Owner-gated product decisions: iteration activation, design change acceptance, replanning, continuation, completion, cancellation, or supersession. | Protected single-document write to `spec.xml`. Reads `tasks.xml` for consistency/readiness verification without modifying it. Requires current-interaction human owner instruction. |

## Authoring and Preview Entry Points

- `iteration create --file PATH` accepts `<iteration-content>` intent (template `iteration.create`), one matching `product`/`research` body and optional `index`, `constraints`, `design`. It generates lifecycle metadata and validates the complete prospective workspace before publishing. Input cannot import confirmations, operation receipts or already-decided criteria/requirements/design. Acceptance comes from either the file or `--criterion`. `--activate` retains the explicit owner-authorization requirement and never accepts product criteria.
- `task revise --add-scope PATH` appends deduplicated includes to repository `.` while preserving all existing repositories and exclusions. `--add-dependency ID` resolves a unique target and emits document-local or project scope. Its revision guard protects the read/merge/write snapshot. Raw `<task-revise><scope>` keeps its existing whole-scope replacement semantics.
- `transaction apply --dry-run` runs prospective validation without publishing changes. Preview envelopes expose `dry_run="true"`; human output says `DRY RUN, nothing written`. `task quick --dry-run --format xml` emits a comment-labeled canonical task-add request, still directly consumable by `task add`.
- `task finish` runs missing start/verify/complete transitions sequentially, advancing one revision per transition. It reports the overall previous/final revision and ordered `<transition>` entries. A later failure returns a nonzero exit, diagnostics on stderr and a `partial="true"` receipt on stdout for earlier committed transitions; it does not roll them back or bypass review. A failure before any transition returns diagnostics only.
- `backlog add` may omit `--id`, `--operation-id`, `--actor`, `--occurred-at`. Transitions still require the target `--id`. Defaults use UTC and unique operations, actor `DOGDOUSPEC_ACTOR` or `agent`; `<backlog-identity>` returns actual values for replay. An explicit operation ID with no time must begin with a valid `yyyyMMddTHHmmssZ` timestamp. Reuse returned identity, payload and revision to retry. Raw XML identity rules remain unchanged. Backlog `kind` is an open token, including project-specific values.
- `backlog record --id <ID> --summary "..."` appends an informational discussion without changing status. `backlog records --id <ID> --last 5` reads append order, including generated lifecycle receipts. Transitions accept optional `--summary` and `--check-command/--check-result/--check-exit-code/--check-kind/--check-summary`; an exit code requires a command and any check requires a result. These reuse existing records/checks/sources without schema migration. A task link on a note is `related-to`; a transition's `--resolving-task` remains `resolved-by`. Check results never decide whether a caller may close the item.

## Structured Check Evidence

```powershell
dogdouspec task record --task "<TASK_ID>" --iteration "<ITERATION_ID>" --kind verification --summary "Regression verification." --check-command "dotnet test" --check-result passed --check-exit-code 0 --check-summary "All selected tests passed." --covers "<CRITERION_ID>" --expected-revision <REV> --format xml
dogdouspec task records --task "<TASK_ID>" --last 5 --kind verification --fields id,created_at,summary,checks,covers --format xml
```

The flags populate existing `<checks><check kind="command" result="passed|failed|skipped" command="..." exit_code="..."><summary>...</summary></check></checks>`. `--check-kind` overrides the default kind; check summary defaults to the record summary. Any check field requires `--check-result`; exit code requires a command. `--covers` links criteria but does not change their status. Read-only history projection is described in [XPath reference](xpath.md#bounded-task-history).

## Terminal Task Immutability

Tasks in `done`, `transferred`, `superseded`, or `cancelled` statuses represent historical facts:
- Attempts to transition terminal tasks or modify their acceptance criteria, constraints, or scope return `TASK_IMMUTABLE` (exit code `4`).
- Attempts to append non-informational records (`completion`, `start`, or active `finding` records) return `TASK_IMMUTABLE`.
- Appending informational discussion or handoff records to terminal tasks remains permitted.

## Blocker Storage and Recovery Contracts

Blockers are stored within the owning `<task>` under `<records>` as an active finding record (`<record kind="finding" status="active">`):
- **Index Terms**: Store `blocker-kind` (e.g. `external`, `dependency`, `environment`, `owner`, `review`), `blocker-owner` (responsible entity, e.g. `owner`, `agent`), and `blocker-review-at` formatted as a compact UTC timestamp `yyyyMMddTHHmmssZ` conforming to `TokenValueType`.
- **Context & Outcome**: Record the unblocking condition in `<context>` and the follow-up execution action in `<outcome>`.
- **Resolution**: Resolving a blocker appends a resolution record (`<record kind="resolution">`) targeting the finding via `<covers><ref relation="resolves" target="<FINDING_ID>"/></covers>`, or sets the finding status to `resolved`.
- **Unblocking Gate**: `task resume` transitions the task to `in-progress` only when all active blocker findings are resolved, dependencies are satisfied, origins are approved, and the iteration is not in `replanning`.
- **Record-Only Mode**: `task block --record-only` records an active blocker finding without transitioning the task's state to `blocked`.
- **Blocker Queue & Modes**: `task blockers` aggregates active blockers, unmet dependencies, and active findings, deterministically ordered by review due dates. Filter with `--mode all` (default), `--mode status-blocked`, or `--mode record-only`.

## Iteration Constraint Commands

```powershell
dogdouspec iteration create --id "<ITERATION_ID>" --kind feature --constraint "environment: .NET 10 is required" --constraint "[configuration] Deterministic builds" --format xml
dogdouspec iteration constraint add --iteration "<ITERATION_ID>" --text "..." [--kind <TOKEN>] [--constraint-id <ID>] --expected-spec-revision <REV> --format xml
dogdouspec iteration constraint list --iteration "<ITERATION_ID>" --format xml
dogdouspec iteration constraint remove --iteration "<ITERATION_ID>" --constraint-id <ID> --expected-spec-revision <REV> --format xml
```

- Creation accepts repeatable `--constraint`; constraints are optional for both feature and research iterations. Creation's `--kind` selects the iteration type, not a constraint kind.
- Constraint `kind` is an optional open token matching `[a-z][a-z0-9-]*`, not a fixed enum. Creation and add without explicit `--kind` recognize `kind: text` and `[kind] text`, lowercase the kind, and store the remaining text. Add with explicit `--kind` lowercases that value and preserves the full supplied text (apart from outer whitespace).
- Add auto-generates a time-first ID when `--constraint-id` is omitted. List is read-only and returns IDs, optional kinds, and text in document order. Remove requires the exact constraint ID. An omitted `--iteration` is resolved only when a unique candidate exists; specify it explicitly when ambiguous.
- Add/remove change only `spec.xml` and advance its revision once through the normal validated atomic commit. Supply its exact observed revision with `--expected-spec-revision`; the CLI resolves the current revision if omitted, without requiring `--revision latest`. A stale explicit value fails with `REVISION_CONFLICT`. Terminal iterations (`completed`, `cancelled`, `superseded`) reject these mutations.
- Both iteration and Task constraints remain effective; the context view presents both without overriding or deduplicating them. Re-read it after constraint changes. Technical authoring does not replace product change or owner confirmation gates.

## Bounded Task Context (`task context`)

`task context` is required before starting or resuming execution of a selected Task. It provides a structured, fail-closed view without loading transient external reports:
- **Command Syntax**:
  ```powershell
  dogdouspec task context --task "<TASK_ID>" [--iteration "<ITERATION_ID>"] [--max-bytes 32768] [--no-history] --format xml|human
  ```
- **Essential Context (Unconditionally Preserved)**: Title, objective, rationale, scope, constraints from both `spec.xml` (`scope="iteration"`) and the Task (`scope="task"`) with optional `kind`, origin requirements, acceptance criteria, active blockers, latest status records, and progression facts (action category, reason code, recommended action, permitted actions, prohibited actions, and authority boundaries). Raw Task queries and `task show` omit iteration constraints and cannot replace this read.
- **Fail-Closed Size Enforcement**: If Essential Context exceeds `--max-bytes` (default: 32 KB), compact blocker summaries may be returned with total/omitted counts, `context_complete="false"`, and a full-context retry command. Read that full context before proceeding; constraints and authority facts are never truncated. If the compact view cannot fit, `LIMIT_EXCEEDED` includes section sizes and the exact retry command.
- **Supplemental Record Deduplication**: Supplemental candidate history automatically excludes records already selected as latest status records in Essential Context, eliminating duplicate serialization.
- **Record Count Accounting**: Context output reports precise metrics: `total_records` (total records on the task), `essential_records` (unconditionally preserved), `supplemental_candidates` (`total_records - essential_records`), `included_records` (`essential_records + supplemental_included`), and `omitted_records` (candidates omitted due to byte limits or `--no-history`).
- **Compact Recovery Mode (`--no-history`)**: When `--no-history` is specified, supplemental candidate budgeting is bypassed entirely (`supplemental_candidates=0`). Only the essential task context and latest status records are included, eliminating historical churn and maximizing token savings for fast-path resumption.
- **Greedy Supplemental Budgeting**: In full mode (without `--no-history`), eligible historical records are budgeted into the remaining byte allocation; omitted records produce `truncated="true"`, `omitted_records="<N>"`, and a query locator.
- **Traceability**: Output reports exact `tasks_revision`, `spec_revision`, and all source document paths.

## Replanning Execution Freeze

When an iteration enters `status="replanning"`:
- Technical execution progress commands (`task update` with `transition="start"`, `"resume"`, `"verify"`, or `"complete"`) fail closed with `ITERATION_REPLANNING_EXECUTION_FROZEN` (exit code `5`).
- Planning and disposition operations (`task add`, `task split`, `task update` with `transition="supersede"|"transfer"|"cancel"`, `change apply`) remain enabled so agents can construct the new plan.
- Disposition rejects unresolved active findings. Resolve explicitly or carry them through atomic cross-iteration transfer; do not infer closure from age. `task record --kind resolution --resolve ID ... --summary REASON` can resolve multiple reviewed targets in one request.

`task record` and `task block` return the created record or blocker finding as
`<record id="..." task="..." document="..." />`, with `command="task record"`
or `command="task block"`, respectively. For `task record`, optional
`--recorded-by` declares a recorder alias; only active findings gate execution and
continuation. Evidence should be informational. Validation and task selection
warn about completion history on open tasks without advancing their lifecycle.

Generated operation receipts store a canonical-XML `request-sha256` value and readable reasons. This is only an idempotency fingerprint: it is not a signature, evidence hash, or authentication mechanism.

## Time and Input Bounds

The task/change/requirement helper requests are rejected before parsing when their UTF-8 payload exceeds the configured XML document limit; any managed document they read is checked against the same bound before it is opened. A write request cannot backdate a modified task or document: `occurred_at` must be at least its current `updated_at` and `created_at`. When backdating is attempted, the engine rejects the request with an `INVALID_ARGUMENT` diagnostic clearly reporting the minimal acceptable timestamp. New tasks are pending except `task quick --start`, which atomically creates a normal in-progress task with `created_at=updated_at=started_at` and a start record.

Task add/update/revise/review also reject new execution timestamps more than five minutes ahead of the current UTC clock. Default task start/revise/review timestamps clamp to the latest committed created/update time, preserving monotonicity. For legacy tasks already dated farther ahead, continuation may reuse that committed time but cannot advance it further into the future. A verified replay retains its original identity and time. Finish uses the same effective timestamp for its sequential steps instead of adding synthetic future seconds. Generic transaction input is still governed by its existing schema/semantic checks; it is not a clock-repair API.

## Document Revisions

Every managed document root contains an authoritative `revision="N"` attribute owned by the engine.

- Mutating CLI commands require revision control: pass `--expected-revision <N>`, `--expected-spec-revision <N>`, `--expected-tasks-revision <N>`, or opt in to auto-resolution with `--revision latest` (supported on `task update`, `task add`, `task split`, and `transaction apply`).
- Constraint add/remove use the separate `--expected-spec-revision` option; omitting it automatically resolves the current spec revision. Do not pass a tasks revision or `--expected-revision` to those commands.
- If explicit expected revisions do not match the current document revision (`actualRevision != expectedRevision`), the command fails with `REVISION_CONFLICT` (exit code `4`).
- Callers must re-query the current document state and recalculate the mutation when revision conflict occurs.

## Multi-Document Transaction Visibility & Filesystem Semantics

As specified in `docs/V1_CLI_CONTRACT.md` (Section 11):

1. **Project Locking**: Writers acquire a single `.dogdouspec` project lock. Readers do not acquire the writer lock.
2. **Individual Whole-File Atomic Replacements**: Writers stage complete replacement files in a workspace-local temporary directory, flush them, and replace target files individually via atomic rename operations.
3. **Unlocked Reader Visibility During Publish**: During a multi-document publish across multiple files, concurrent readers may temporarily observe a mix of complete old and complete new revisions across different files. Readers always observe a complete valid document (never a partial or corrupted file). Simultaneous multi-file visibility across the entire filesystem is not claimed.
4. **Crash Recovery Convergence**: If a process terminates mid-publish, a minimal recovery marker in the CLI temporary area allows startup recovery to complete or roll back the prepared transaction to a single valid set before serving any subsequent write.
5. **No Success on Partial Commit**: The engine never returns success on a partial commit.

## Request XML Templates

Use `dogdouspec template list` to discover all available built-in request templates, their categories, descriptions, and target documents. Use `dogdouspec template show --name <NAME>` to view exact XML templates for public requests:

- `task.update`: Task update request template.
- `task.review`: Structured Task review request template.
- `task.add`: Task add request template.
- `task.revise`: Task revise request template.
- `task.split`: Task split request template.
- `requirement.propose`: Requirement propose request template.
- `change.propose`: Mid-flight change propose request template.
- `change.apply`: Replanned change apply request template.
- `transaction.apply`: Multi-document transaction request template.
- `iteration.confirmation`: Iteration confirmation request template.
- `iteration.create`: Complete iteration creation intent for `iteration create --file`; not a mutation request for `transaction apply`.
- `record.discussion`: Discussion record template for task records.
- `record.finding`: Finding record template for task records.
- `record.verification`: Verification record template for task records.
- `knowledge.entry`: Knowledge entry template for `knowledge.xml`.
- `backlog.item`: Backlog item template for `backlog.xml`.

Example:
```powershell
dogdouspec template list
dogdouspec template show --name task.add
dogdouspec template show --name change.propose
dogdouspec template show --name change.apply
```
