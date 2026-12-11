# Authority & Lifecycle Reference

DogdouSpec maintains a strict, unbypassable boundary between technical task automation and product authority.

## Authority Matrix

| Domain | Technical Agent Authority | Product Owner Authority | Schema Dispositions |
| :--- | :--- | :--- | :--- |
| **Tasks & Code** | Autonomous: start/verify/complete tasks, add/revise/split tasks, update acceptance criteria, capture context, and record findings/discussions. | Sets task priorities, reviews milestones. | `pending`, `in-progress`, `blocked`, `verification`, `done`, `transferred`, `superseded`, `cancelled` |
| **Iteration Constraints** | Define iteration-wide technical, environment, and configuration constraints with `iteration create --constraint` or `iteration constraint add|list|remove`, within approved product scope and existing owner rules. | Sets environment standards and baseline policies; approves material changes to product scope, architecture, or acceptance. | Text with optional open-token `kind` (e.g. `environment`, `configuration`); add/remove reject terminal iterations |
| **Requirements** | Propose new requirements (`status="proposed"` via `requirement propose` or `change propose`). Cannot approve, supersede, or withdraw. | Explicit owner disposition (`approved`, `superseded`, `withdrawn`) via `iteration confirm`. | `proposed`, `approved`, `superseded`, `withdrawn` |
| **Design Decisions** | Propose new design decisions (`status="proposed"`). Cannot accept, reject, or supersede. | Explicit owner disposition (`accepted`, `rejected`, `superseded`) via `iteration confirm`. | `proposed`, `accepted`, `rejected`, `superseded` |
| **Research Questions** | Open new research questions (`status="open"`). Cannot answer, defer, or withdraw. | Explicit owner disposition (`answered`, `deferred`, `withdrawn`) via `iteration confirm`. | `open`, `answered`, `deferred`, `withdrawn` |
| **Product Criteria** | Technical criteria on tasks. Cannot decide product criteria (`decision="pending"`). | Explicit owner decision (`accepted`, `rejected`, `waived`) via `iteration confirm`. | `pending`, `accepted`, `rejected`, `waived` |
| **Iteration Lifecycle** | Evaluate read-only readiness (`iteration readiness`). Never auto-complete or continue iterations. | Explicit owner confirmation action via `iteration confirm`. | `draft`, `active`, `replanning`, `completed`, `cancelled`, `superseded` |

## Protected State Guards

An actual review can be saved with `task review record --task <ID> --summary
"..."`, optionally declaring actor/result. This is an informational discussion
and supports terminal follow-ups. Use `task review status` and `records` to
distinguish notes from explicit formal submissions. A note's result does not
change task status, criteria, findings or formal approval. Callers choose their
next action; actor strings are reported provenance.

The core engine enforces protected state rules during all low-level mutations (`append`, `transaction apply`):
- Attempting to set or change `iteration/@status` or `iteration/@completed_at` returns `OWNER_DECISION_REQUIRED` (exit code `5`).
- Attempting to add non-proposed requirements, non-proposed design decisions, non-open research questions, or non-pending product criteria returns `OWNER_DECISION_REQUIRED`.
- Attempting to modify decided requirements, design decisions, research questions, or acceptance criteria returns `OWNER_DECISION_REQUIRED`.
- Generic mutations cannot append confirmation records.
- Tasks in terminal status (`done`, `transferred`, `superseded`, `cancelled`) are immutable; metadata edits or non-informational appends return `TASK_IMMUTABLE` (exit code `4`).
- Terminal dispositions reject active findings. During replanning, explicit
  `change apply` resolution of a stranded active finding on a superseded,
  transferred or cancelled task preserves terminal metadata and adds cited
  resolution history. This is not permission to reopen or rewrite the task.
- Execution transitions (`start`, `resume`, `verify`, `complete`) require every requirement origin to exist and be `approved`. An operational Task instead has exactly one current-iteration `supports` origin; it may execute only while active, never satisfies Requirement coverage, and remains a normal non-terminal readiness blocker.

## Surprise, Change, & Replanning Protocol

Iteration constraints live in `spec.xml` and apply alongside Task constraints.
Read `task context --no-history` before starting or resuming a Task; it exposes
both scopes. Adding or removing a technical constraint does not approve a
Requirement, waive acceptance, override an owner rule, or authorize a product
change. Use the product change and owner confirmation paths when those
boundaries would change. Constraint mutations use the `spec.xml` revision via
`--expected-spec-revision`, independently of the Task document revision.

When encountering unexpected technical findings, requirements evolution, or scope changes during an iteration:

1. **Local Technical Elaboration**:
   - If constraints, test criteria, dependencies, or scope need elaboration for an existing task without changing product requirements, use `dogdouspec task revise`.
   - If a large task should be broken into multiple focused subtasks, use `dogdouspec task split`.
   - If a new technical task is needed for an existing approved requirement, use `dogdouspec task add`.

2. **Material Product Requirement / Architecture Change**:
   - If implementation reveals a missing requirement, an invalid requirement, or an architectural replan:
     1. Invoke `dogdouspec change propose` (or `requirement propose`) to attach an active finding record (`status="active"`, `kind="finding"`), freeze affected tasks to `status="blocked"`, and propose the new requirement in `spec.xml`.
     2. Stop execution progress and present the discovery to the product owner.
     3. The product owner instructs `dogdouspec iteration confirm` with `action="replan"`, approving/superseding/withdrawing requirements.
     4. During `status="replanning"`, technical execution is frozen (`ITERATION_REPLANNING_EXECUTION_FROZEN`). Use `dogdouspec change apply` to resolve active findings, supersede/transfer blocked tasks, and add successor tasks. A replacement requirement must include `sources/ref relation="supersedes"` to the old requirement.
     5. The product owner instructs `dogdouspec iteration confirm` with `action="continue"` to resume active execution.

## Continuation Gate Conditions (`action="continue"`)

When the product owner instructs `dogdouspec iteration confirm` with `action="continue"`, the engine verifies:
1. **No Proposed Requirements**: Every requirement in `spec.xml` has been decided (`approved`, `superseded`, or `withdrawn`). Returns `OWNER_DECISION_REQUIRED` if proposed requirements remain.
2. **No Active Findings**: No task in `tasks.xml` contains an unresolved active finding record (`kind="finding"` with `status="active"`). Returns `ITERATION_COMPLETION_PREDICATE_FAILED` if unresolved findings exist.
   Readiness reports this same condition before continuation, including on terminal tasks.
3. **Requirement Successor Alignment**: Every superseded requirement must have a finally approved successor with `sources/ref relation="supersedes"`; every such provenance target must itself be finally superseded; every non-terminal task origin must be finally approved; and an approved proposed successor must have non-terminal task coverage. Returns `REQUIREMENT_SUCCESSOR_MISSING` on any mismatch.

## Iteration Readiness (`iteration readiness`)

Discovery and authoring helpers do not add authority. `task records` is a derived
read view; structured `checks` are reported evidence and never automatic review
approval or owner acceptance. `iteration create --file` accepts only undecided
intent; `--activate` still requires explicit current-interaction owner direction.
Product suggestions recorded as research backlog remain undecided until research
and an owner decision establish their scope and acceptance.

`dogdouspec iteration readiness` is a deterministic, **read-only** assessment tool:

```powershell
dogdouspec iteration readiness --iteration "<ITERATION_ID>" --phase activation --format xml
dogdouspec iteration readiness --iteration "<ITERATION_ID>" --phase completion --format xml
```

- Reports `technically_ready="true|false"`, current revisions, passed/failed technical checks, and pending product decisions.
- `technically_ready="true"` indicates technical gating conditions are satisfied. It is a necessary prerequisite for owner review, **not** product acceptance.
- In Git-backed workspaces, readiness verifies actual VCS working tree cleanliness: untracked or dirty managed documents (`.dogdouspec/*`) report `vcs_clean="false"` and fail technical readiness, ensuring governed state is transport-ready before activation or completion.

## Iteration Confirmation (`iteration confirm`)

`iteration confirm` is the authoritative write command for lifecycle state changes and product approvals:

- Must only be invoked when the human product owner has given explicit instruction in the **current interaction**.
- The `actor` attribute records provenance (e.g. `actor="owner-instruction"`), not cryptographic identity.
- Every confirm request verifies expected document revisions, deep live-state consistency, and timestamp alignment.
- The command mutates and increments `spec.xml` only; `tasks.xml` is checked for revision/readiness consistency and remains byte-identical.

### Supported Confirmation Actions (`ConfirmationActionType`)

| Action | Transition / Effect | Description |
| :--- | :--- | :--- |
| `activate` | `draft` -> `active` | Activates a draft iteration; approves baseline requirements and accepts baseline design decisions. |
| `accept-design-change` | (active state preserved) | Formally accepts an updated or newly proposed design decision during active execution. |
| `replan` | `active` -> `replanning` | Moves active iteration into replanning to adjust requirements, architecture, or scope. Freezes technical execution progress. |
| `continue` | `replanning` -> `active` | Resumes active iteration execution after verifying no proposed requirements, no active findings, and full task alignment. |
| `complete` | `active` -> `completed` | Marks iteration completed upon owner acceptance of product criteria. Sets `completed_at`. |
| `cancel` | `draft|active|replanning` -> `cancelled` | Cancels the iteration. |
| `supersede` | `draft|active|replanning` -> `superseded` | Supersedes the iteration with a successor iteration. |
