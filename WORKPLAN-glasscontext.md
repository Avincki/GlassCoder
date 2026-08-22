# Workplan — GlassContext compatibility

<!-- Authored by Claude Code, 2026-08-16. Verified against GlassCoder at
     f2944de and GlassContext at dbeb68b.

     Continues the numbering in WORKPLAN.md, which is executed through task 76.
     Tasks 77-84 are the GlassCoder half of docs/NewFeatures/glasscontext-*.html.
     Those pages proposed five tasks (77-81); this plan splits the workplan
     runner into reading (78) and executing (79), and separates the sidecar hint
     and the todo seeding that were folded into other tasks there, because each
     is independently shippable and testable.

     Written in workplan format v2 — the format GlassContext emitted when this
     plan was authored, and the one task 78 taught this harness to read.

     Updated 2026-08-22: the format grew a second level. A task is the human
     unit and keeps its hour estimate; a subtask is what one run accomplishes
     and carries the step budget, the slug and the oracle. Task 78 now covers
     v2.1 on both sides (GlassContext 493e6f5, GlassCoder 3cff2fd).

     The three tasks that were several runs' work written as one — 78, 79 and
     84 — are now split. The rest are one run each and stay undecomposed, which
     is what a task small enough to run should look like: it carries the slug,
     the budget and the oracle itself and has no subtasks at all. -->

**Total estimated time:** 52h (~6.5d)

**Total agent steps:** ~184

### The contract

GlassContext is the producer, GlassCoder the consumer. As of GlassContext
`dbeb68b` the producing side of every item below is built and tested; nothing
here is blocked on it.

| Artifact | Produced by | Consumed by | Status |
|---|---|---|---|
| `CLAUDE.agent.md` (FILE 8) | `AgentProfileEmitter` — a ~470-token brief, always regenerated | `Context:RootContextFiles` | config only (77) |
| `WORKPLAN.md` v2.1 | `Workplan.ToMarkdown()` — tasks in hours, subtasks in steps | a runner this plan builds | 78, 79 |
| the slug marker | stable per **runnable unit**, survives renumbering | `AgentRunRequest.TaskId` | 78 |
| `**Oracle:** dotnet test --filter X` | optional, on the unit that gets run | `VerificationRequest.TestFilter` | 80 |
| `docs/llms/<mirrored path>.md` + `.intent.json` | DocGen, path-mirrored | `read_file` on demand | 82 |
| `metrics.jsonl` | this harness | `WorkplanMetricsImporter`, joined **by slug** | 78 |

**The one rule that cannot be got wrong:** `AgentRunRequest.TaskId` must be the
slug of **the unit that was run** — the subtask where a task has them, the task
itself where it does not. GlassContext joins run outcomes onto the plan by that
key and by nothing else, because position changes whenever a plan is reordered.
A runner that passes `"workplan-3"` produces metrics that silently attach to
whatever is third next week.

## 77. Load CLAUDE.agent.md as root context and measure what it is worth

<!-- task:load-agent-profile -->

- [ ] **Estimated time:** 0.5d · **Steps:** ~8

**Target files:** `config/appsettings.json`, `config/arm-agent-profile.json`

**Oracle:** `dotnet test --filter ContextAssemblyTests`

`Context:RootContextFiles` defaults to `[]`, so the worker currently has no
product identity unless the goal string carries it, and `ProvenanceStamper
.JudgeFreshness` returns fresh-by-default while measuring nothing. Point it at a
GlassContext-managed repository's `CLAUDE.agent.md` and run the suite against
`StandardArms.NoContext`, which already exists and today compares an empty list
to an empty list.

Do this first and do not skip the measurement: it is the only thing that turns
"generated context helps" from a plausibility argument into a pass@1 delta.
Do **not** raise `MaxRootContextTokens` (6,000) to make a document fit — the
profile is built to sit near 470 tokens, and a file that needs a bigger budget
is the wrong file.

## 78. Read workplan format v2.1

<!-- task:parse-workplan-v2 -->

- [x] **Estimated time:** 1.5d

**Oracle:** `dotnet test --filter Workplan`

A reader for the format, separate from anything that executes it. The task-level
oracle above spans both subtasks and is the acceptance check for the whole; each
subtask below is graded by its own.

Round-trip is the property that matters at both levels: parse a plan, re-render
it, and get the same bytes. GlassContext has the mirror-image tests; port its
fixtures rather than inventing new ones, so the two sides cannot drift into
disagreeing about a format whose disagreements are silent.

### 78.1 Read and round-trip the task level

<!-- task:read-task-level -->

- [x] **Steps:** ~22

**Target files:** `src/GlassCoder.Core/Planning/Workplan.cs`, `tests/GlassCoder.Core.Tests/WorkplanReaderTests.cs`

**Oracle:** `dotnet test --filter WorkplanReaderTests`

Per task (`##`): the slug from the marker comment, the title from its heading,
the checkbox state, the hour estimate and optional `**Steps:** ~N`, the optional
`**Target files:**` list, the optional `**Oracle:**` command, and the description
body. First slug wins, so a plan that quotes another task's marker in its own
prose still reads correctly.

Tolerate v1 — no slug, no oracle — because the plans in this repository are v1
today; derive the slug from the title the way `Workplan.Slugify` does, so the
join key exists either way. Keep the preamble, the heading numbers and the line
endings verbatim: this reader is handed documents it did not write, and a round
trip that is faithful except for a byte is not one. `Tick` edits a single
checkbox character rather than re-rendering, for the same reason.

### 78.2 Read the subtask level

<!-- task:read-subtask-level -->

- [x] **Steps:** ~24

**Target files:** `src/GlassCoder.Core/Planning/Workplan.cs`, `tests/GlassCoder.Core.Tests/WorkplanSubtaskTests.cs`

**Oracle:** `dotnet test --filter WorkplanSubtaskTests`

Per subtask (`###`, numbered `N.M`): the same fields except the hour estimate,
which a subtask does not have. Its checkbox line is `- [ ] **Steps:** ~N` and its
budget is the only size it carries. Field lines belong to the innermost open
block, so a subtask's slug and oracle are its own and never its parent's.

`Workplan.RunnableUnits()` is the level a run happens at: subtasks where a task
has them, the task itself where it does not. `Tick` finds a subtask's box by a
different pattern from a task's, so a passing subtask cannot tick its parent.

A `###` heading opens a subtask only when it declares one — a slug marker, or a
checkbox line that is a checkbox and nothing else. Hand-written plans use `###`
for section headings, including this one; promoting `### Acceptance` to a subtask
would hand the runner a unit with no oracle to run and then report as needing a
human decision.

## 79. A workplan runner in the console host

<!-- task:workplan-runner -->

- [x] **Estimated time:** 1.5d

Executing a plan, split from reading one. No task-level oracle: the two
subtasks below are graded by different classes, and a third filter spanning both
would only tick a box neither of them earned.

### 79.1 A workplan verb on the command line

<!-- task:workplan-verb -->

- [x] **Steps:** ~10

**Target files:** `src/GlassCoder.Host/CommandLine.cs`, `src/GlassCoder.Host/Program.cs`, `tests/GlassCoder.Core.Tests/WorkplanCommandLineTests.cs`

**Oracle:** `dotnet test --filter WorkplanCommandLineTests`

A `workplan` verb beside `run`, `suite`, `fixtures` and `ablate`:
`glasscoder workplan --plan WORKPLAN.md [--repo <path>] [--config <path>]`.
It takes the same `--repo` and `--config` as every other verb, is refused before
anything starts when `--plan` is missing, and appears in the usage text without
disturbing the verbs already there.

Exit codes follow `HostExitCode` — `0` when every unit passed, `1` when one did
not, `3` when a limit stopped one. Unticked work is not success, whatever the
reason.

### 79.2 Run the unticked units and tick on verified completion

<!-- task:run-and-tick-units -->

- [x] **Steps:** ~26

**Target files:** `src/GlassCoder.Core/Planning/WorkplanRunner.cs`, `tests/GlassCoder.Core.Tests/WorkplanRunnerTests.cs`

**Oracle:** `dotnet test --filter WorkplanRunnerTests`

For each unticked **runnable unit** in order, issue an `AgentRunRequest` with
`TaskId = <slug>`, `Goal` = title plus description plus target files, and
`Attempt` incremented when the same slug is retried — read from `metrics.jsonl`
rather than from memory, because a retry is a fresh invocation and attempt
numbers that restarted at 1 would report every unit as solved first try. Run the
ladder. **Tick the checkbox only when verification passed**: the checkbox becomes
a record of oracle outcomes rather than of the model's opinion, which is the
whole reason this harness exists. Nothing but that one character changes in the
file.

Units and not tasks: a task with subtasks is the human unit and is several runs
by construction, so running it whole would spend one step budget on all of them
and grade the lot against whichever oracle was read first. A subtask's goal
carries its task as labelled framing and asks for the part only.

Stop at the first failure — the work is dependency-ordered, so running past a
failed prerequisite measures nothing — and resume at the first unticked unit on
re-invocation, because the file on disk is the state. A unit with no oracle line
runs but is **never ticked automatically**; report it as needing a human
decision.

## 80. Honour the per-task oracle as the run's test filter

<!-- task:oracle-as-test-filter -->

- [ ] **Estimated time:** 0.5d · **Steps:** ~12

**Target files:** `src/GlassCoder.Core/Planning/WorkplanRunner.cs`, `src/GlassCoder.Core/Verification/VerificationLadder.cs`

**Oracle:** `dotnet test --filter WorkplanOracleTests`

`VerificationRequest.TestFilter` already exists and already scopes the unit-test
rung. Pass the `**Oracle:**` line's `--filter` expression straight into it, and
gate the checkbox on that rung specifically: a task whose named tests fail is not
done, whatever the other rungs said.

Guard the failure mode that makes an oracle worse than none — a filter matching
zero tests must fail the task loudly, not pass it vacuously. `list_tests` and the
zero-match refusal work from tasks 51 and 70 already know how to say this.

## 81. Stamp the context by content, not only by timestamp

<!-- task:context-content-hash -->

- [ ] **Estimated time:** 0.5d · **Steps:** ~10

**Target files:** `src/GlassCoder.Core/Provenance/ProvenanceStamper.cs`, `src/GlassCoder.Core/Metrics/RunMetrics.cs`

**Oracle:** `dotnet test --filter ProvenanceTests`

`JudgeFreshness` compares the newest `RootContextFiles` mtime against the newest
source file. That answers "might it be stale", which is the right question for a
warning and the wrong one for a comparison: two runs can carry identical context
with different timestamps, or different context with the same one.

Add a content hash of the concatenated root context files to `ProvenanceStamp`
and carry it into `RunMetrics`, so a fresh-versus-stale ablation keys on what the
run actually saw. Keep the mtime judgement — it is what makes the warning cheap;
the hash is what makes the comparison trustworthy.

## 82. Hint the intent sidecar on first touch of a file

<!-- task:intent-sidecar-hint -->

- [ ] **Estimated time:** 0.5d · **Steps:** ~12

**Target files:** `src/GlassCoder.Tools/FileSystem/ReadFileTool.cs`, `src/GlassCoder.Core/Context/ContextAssembler.cs`

**Oracle:** `dotnet test --filter IntentHintTests`

When the agent reads a source file for the first time in a run, append one line
to the observation naming its documentation page — `src/foo/Bar.cs` →
`docs/llms/foo/Bar.md`, with the `.intent.json` sidecar beside it. One line, on
the observation, not a dump of the tree: even a small documentation tree is the
wrong resident set, and the profile in task 77 deliberately tells the worker to
retrieve rather than preload.

Measure whether it moves tokens-to-solve. If it does not, the hint is costing a
line per read for nothing and should be deleted rather than kept out of
politeness.

## 83. Keep the task's plan visible after compaction

<!-- task:seed-and-reinject-todos -->

- [ ] **Estimated time:** 0.5d · **Steps:** ~12

**Target files:** `src/GlassCoder.Tools/Planning/TodoTool.cs`, `src/GlassCoder.Core/Context/IConversationCompactor.cs`

**Oracle:** `dotnet test --filter TodoCompactionTests`

`update_todos` is invented mid-run and falls out of the window when the
conversation is compacted. Seed it from the workplan task's description and
target files at step 0, and re-inject the current list after each compaction.

The failure this addresses is not "lost in a huge tree" — on a small C# solution
that does not happen. It is run `e426f418`: a finished todo list impersonating a
finished goal. Seeding from a task with an oracle attached means the list and the
ground truth come from the same place, so agreeing with itself is no longer
evidence.

## 84. Run a tutorial workplan from empty as a project-scale benchmark

<!-- task:tutorial-workplan-benchmark -->

- [ ] **Estimated time:** 1d

An ordinary workplan executes against a live, moving repository, so its runs
measure progress rather than comparable capability — keep those out of ablation
comparisons. GlassContext's Module F tutorial generator is the exception: it
mines a finished project's history into a from-scratch rebuild plan, and a plan
that starts from an empty directory starts byte-identical on every arm, exactly
like a suite fixture.

The result is a project-scale benchmark generated from a real project rather than
hand-written — the natural successor to suite-01 through suite-08. Depends on 79
and 80; the per-subtask oracles are what make it a benchmark rather than a demo.

No task-level oracle: the class this task previously named, `SuiteFixtureTests`,
does not exist in this repository. A filter matching nothing runs clean, which is
the one failure mode that makes an oracle worse than none — the real suite class
is `TaskSuiteAndAblationTests`, and the subtasks below name what they create.

### 84.1 Materialise a tutorial workplan as a suite fixture

<!-- task:tutorial-fixture -->

- [ ] **Steps:** ~20

**Target files:** `src/GlassCoder.Lab/Suite/`, `tests/GlassCoder.Lab.Tests/TutorialFixtureTests.cs`

**Oracle:** `dotnet test --filter TutorialFixtureTests`

A suite entry whose fixture is an empty directory plus a Module F plan, alongside
the hand-written ones `TaskSuiteAndAblationTests` already covers. Materialising it
twice must start from a clean fixture, the way every other fixture does — that
property is what makes an arm comparable rather than merely repeatable.

Every subtask in the generated plan must carry an oracle, and one that names tests
the run does not itself write. A rebuild plan mined from a finished project can
take them from that project; a plan whose agent writes both the implementation and
the test that grades it measures agreement with itself.

### 84.2 An arm that runs the plan from an empty directory

<!-- task:tutorial-arm -->

- [ ] **Steps:** ~16

**Target files:** `config/arm-tutorial-benchmark.json`, `tests/GlassCoder.Lab.Tests/TutorialArmTests.cs`

**Oracle:** `dotnet test --filter TutorialArmTests`

An arm that changes exactly one lever against the baseline, like every other arm
in the catalogue, and whose name is unique across it. It drives the fixture from
84.1 through the workplan runner rather than through a single goal, so what is
measured is a plan being executed and not a paragraph being pasted.

### 84.3 Run both arms and read the delta

<!-- task:tutorial-benchmark-delta -->

- [ ] **Steps:** ~12

No oracle, deliberately. Running the fixture with the generated context and again
under `no-context` produces a pass@1 and tokens-to-solve comparison, and a
comparison is a number a person reads rather than a test that passes. A filter
invented to tick this box would be measuring nothing.

This is the subtask the other eighty-three exist for. Leave the box unticked until
someone has read the two arms side by side and written down what they say.

### Acceptance

- Running the suite with `CLAUDE.agent.md` as root context produces a measured
  pass@1 and tokens-to-solve delta against `no-context` — a number, not an
  opinion.
- A workplan checkbox is ticked by the harness only after that unit's named tests
  passed; a run the model merely believed finished leaves the box unticked.
- Re-invoking the runner after an interruption resumes at the first unchecked
  unit, with attempt numbers intact in the metrics.
- `metrics.jsonl` records each run against the **slug of the unit that was run**,
  and GlassContext's Workplan tab joins them onto the plan with no unmatched ids.
- A subtask that passes ticks its own box and not its parent's.
- A unit whose oracle filter matches no tests fails loudly rather than passing.
- Two runs carrying identical root context share a context hash, whatever their
  file timestamps say.
- A tutorial workplan executed from an empty directory yields per-arm comparable
  metrics and counts as a project-scale suite entry.
