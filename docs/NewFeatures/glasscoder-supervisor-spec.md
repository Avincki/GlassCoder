# GlassCoder Supervisor — Implementation Specification

**Status:** Draft for review
**Date:** 2026-08-26
**Scope:** Parallel observation-mode supervisor with tool-boundary barrier and advisory injection

---

## 0. Verification notice

This document contains design decisions (safe to disagree with) and technical
claims (verifiable). Claims I am not fully certain of are marked inline with
**[VERIFY]**. Do not treat those as settled — check them against current docs or
a probe before building on them.

Two open questions block sections 6 and 8. They are listed in §13.

---

## 1. Purpose and boundaries

The supervisor detects **trajectory-level** failure — loops, dead ends, repeated
approaches, budget burn without progress. It does not grade patches. That is the
critic's job.

| Role | Input | Question answered | Output |
|---|---|---|---|
| Worker (TheBeast) | Task + context | What edit do I make? | Tool calls, patches |
| Critic (Spark) | Patch, build, tests | Is this output good? | Per-patch verdict |
| Supervisor (Spark) | Step ledger | Is this run going anywhere? | Advisory injection |

**Hard constraint:** the supervisor never sees source code and is forbidden from
making claims about code. This is a direct consequence of the
ClaudeContextGenerator failure, where a reviewer blind to source hallucinated
tool and API names while passing accuracy review. Giving it source would
recreate the worker's tunnel vision and break the cost model. The fix is to
remove code claims from its output space entirely.

**v1 is advisory only.** The supervisor injects text; the worker decides. It has
no authority to revert, abort, or rewrite the worker's plan. See §7 for why this
constrains the verdict set, and §12 for the escalation path.

---

## 2. Sequence — authoritative ordering

This ordering differs from the initial sketch in one respect: **the model call
moves after revalidation, not before.** Rationale in §2.1.

1. **Emit.** Worker writes an event to the supervisor channel at each loop step
   (before tool dispatch and after tool completion). Non-blocking.
2. **Detect.** Deterministic predicate evaluates the event stream. No model call.
   No tokens.
3. **Arm.** On a positive predicate, the barrier is armed with an arming
   deadline. Nothing has been decided yet. The worker is not yet blocked.
4. **Complete.** Worker finishes its in-flight tool execution and writes the
   result into the ledger. Interrupting mid-tool is never permitted.
5. **Block.** Worker checks the barrier and blocks with a hard timeout.
6. **Revalidate.** The *same* deterministic predicate re-runs against the
   post-tool ledger. If the new result cleared the condition, release
   immediately. Cost: zero tokens, sub-millisecond.
7. **Deliberate.** Only if the predicate survived, call the supervisor model with
   the step ledger under a hard timeout and a linked cancellation token.
8. **Inject.** Build the injection from a closed template (§6). Append to the
   worker's message list and to the pinned block.
9. **Release.** Barrier opens. Worker continues.
10. **Log.** Write the intervention record (§10).

### 2.1 Why the model call moves

In the original ordering, detection involves the model call, then the worker is
paused, then the tool result is checked. That spends a model call speculatively
and holds the worker at the barrier while a second call runs.

With the deterministic predicate first:

- The worker never blocks on a speculative model call.
- You only pay tokens for interventions that survived new evidence.
- The pre- and post-tool predicate states are both logged, which makes
  "was this intervention justified" an answerable question rather than a
  judgement call.

---

## 3. Detectors

All detectors are deterministic, in-process, and cheap. They run on every event.
Thresholds are configuration, not constants — every value below is a **starting
point to be tuned against the frozen task set**, not a recommendation.

| Id | Condition | Starting threshold |
|---|---|---|
| `REPEAT_CALL` | Hash of (tool name + normalised args) already seen this run | 2nd occurrence |
| `FILE_CHURN` | Same file edited N times with tests-passing count unchanged | N = 3 |
| `FLAT_VERIFY` | Mutation score and test count both unchanged across K iterations | K = 4 |
| `SAME_ERROR` | Identical compiler error signature recurring | 3rd occurrence |
| `BUDGET_BURN` | X% of token budget consumed with no green build | X = 60 |

Notes:

- Argument normalisation must strip whitespace and ordering before hashing, or
  `REPEAT_CALL` will miss trivially reworded repeats.
- `FLAT_VERIFY` requires that the critic's verification delta is written into the
  ledger on every iteration, including failures.
- Detectors return a `TriggerId` plus the evidence that fired them. The evidence
  goes into the ledger sent to the model — the model should not have to re-derive
  why it was woken.

---

## 4. Refractory control

Detectors run against history, and history changes slowly. A trigger firing at
iteration 12 will very likely still hold at 13, 14 and 15. Without suppression
this produces an intervention storm: every step injects, the token budget is
consumed, and the worker's context fills with supervisor text.

1. **Per-trigger cooldown.** After an injection from trigger T, suppress T for
   K iterations. Starting value K = 3.
2. **Global cap.** Maximum N interventions per run. Starting value N = 5. On
   exhaustion, log and stop supervising — do not silently continue detecting.
3. **Ledger-hash guard.** A trigger that fires, injects, and fires again against
   an unchanged ledger hash is a **bug**, not a signal. Log it at warning level
   and suppress.

---

## 5. Barrier — timeouts and deadlock avoidance

Three ways this deadlocks in practice. Each needs an explicit deadline.

| Failure | Cause | Mitigation |
|---|---|---|
| Supervisor call hangs | Spark saturated, endpoint down | Hard barrier timeout. On expiry, **release without injection** and log a miss. |
| Tool never returns | Long build, hung host process | Arming deadline. A stale armed barrier must not fire three iterations later against a ledger it no longer describes. |
| Run completes mid-deliberation | Worker succeeded while supervisor was thinking | Supervisor call takes a `CancellationToken` linked to run completion. |

**Governing rule: a supervisor that can stall the worker indefinitely is worse
than no supervisor.** Every path out of the barrier must terminate.

### 5.1 Mechanism

- Event stream: `System.Threading.Channels` — unbounded or bounded-with-drop.
  A bounded channel that blocks the writer would let the supervisor backpressure
  the worker, which violates observation mode.
- Barrier: `SemaphoreSlim.WaitAsync(timeout, cancellationToken)`.
- **[VERIFY]** I do not believe .NET 8 ships a public `AsyncManualResetEvent` in
  the BCL; the usual approach is a `TaskCompletionSource`-based wrapper. Confirm
  before designing around it.

---

## 6. Injection

### 6.1 Placement — chat template safety

Most tool-calling chat templates expect the assistant's `tool_call` message and
the corresponding `tool` result message to be **adjacent**. Injecting between
them can break parsing in ways that surface as apparent model-quality problems.

**Rule: inject strictly after the tool result message.**

Two options:

| Option | Pro | Con |
|---|---|---|
| **A.** Separate `user`-role message with an unmistakable marker prefix | Clean attribution; worker can distinguish supervisor from tool | Some templates dislike a user message where an assistant turn is expected |
| **B.** Append to the tool result content under a delimiter | Zero template risk | Worker may attribute the guidance to the tool |

**Recommendation: start with A.** Verify by sending one real request through your
actual Qwen3 XML parser path and inspecting the *rendered prompt*, not the
response. **[VERIFY]** — the tool-call parser in use was `qwen3_xml` on TheBeast
and `qwen3_coder` on the Spark; template behaviour may differ between them.

### 6.2 Survival across compaction

This is the failure mode you would never notice.

An injected chat message gets diluted or compacted away. Metrics will show the
supervisor "working" — interventions logged, transcript entries green — while the
worker has already forgotten the guidance.

**Every injection writes to two places:**

1. The immediate turn (the message described in §6.1).
2. A **pinned block** that the compaction step is forbidden from dropping.

If it only exists as a message, the intervention silently evaporates at the next
compaction. This requirement is non-negotiable and is the single highest-risk
item in the spec.

### 6.3 Closed output template

The model's response is constrained. It does not emit free-form prose.

```
verdict:  REDIRECT | ENRICH_CONTEXT | CONTINUE
reason:   <short string, no code identifiers>
forbid:   [<approach ids already attempted>]
```

A closed set cannot hallucinate a tool name, is trivially loggable, and makes
intervention quality measurable. Free-form advice appended to the worker's
context is the version of this that fails quietly.

Reject and retry once on schema violation; on second failure, release without
injection and log.

---

## 7. Verdict set under advisory mode

The original five-verdict enum assumed the supervisor could act. In advisory
mode it cannot.

| Verdict | Advisory v1 | Note |
|---|---|---|
| `CONTINUE` | Available | No injection; log only |
| `REDIRECT` | Available | Writes forbidden-approach list to pinned block |
| `ENRICH_CONTEXT` | Available | Dispatches existing `lookup_intent` / spike path |
| `BACKTRACK` | **Not available** | Requires git-checkpoint revert authority |
| `ABORT` | **Not available** | Requires loop-termination authority |

The two available action verdicts are also the two weakest, because the worker
can ignore them. This makes **compliance** a first-class metric (§10). If
compliance runs low, the answer is not a better prompt — it is escalation (§12).

---

## 8. Transcript pane

### 8.1 Model the source, do not colour a string

```csharp
public sealed record TranscriptEntry(
    TranscriptSource Source,   // Worker | Tool | Critic | Supervisor
    EntryKind        Kind,
    string           Text,
    int              Iteration,
    string?          TriggerId);
```

The view maps `Source` to a brush. Colour must not be the only carrier of
meaning — you will want to filter by source, export supervisor-only traces, and
count interventions, none of which works if the colour is the semantics.

### 8.2 On green specifically

- Green almost certainly already means "passing build" in this pane. Supervisor
  interventions are **not** successes. Use a distinct hue plus a text label or
  glyph so the two are not confusable at a glance.
- Colour alone is a weak channel under red/green colour vision deficiency. A
  prefix label costs nothing.

### 8.3 Show the pause

When the worker is blocked at the barrier, the UI must show a visible
"waiting on supervisor" state. Without it, the first slow supervisor call looks
like an application hang and you will debug the wrong subsystem.

### 8.4 WPF threading

The supervisor runs on a background task, so appending to a bound collection
requires either dispatcher marshalling or `BindingOperations.EnableCollectionSynchronization`.
**[VERIFY]** — check current docs for exact semantics rather than relying on
recall.

---

## 9. Effect on the evaluation harness

The frozen-task-set plan varies one harness variable at a time. Parallelism
reintroduces non-determinism: barrier timing depends on latency, so supervisor-on
runs stop being reproducible and the on/off delta acquires a noise band that may
exceed the effect being measured.

Mitigations:

1. The barrier point is already deterministic (tool-completion boundary). This is
   most of the battle.
2. Log every supervisor decision with its **iteration index**.
3. Build a **replay mode** that re-injects the recorded text at the recorded
   indices. A worker regression can then be tested against a fixed supervisor
   trace.

Without (3), supervisor-on results are not comparable across builds.

---

## 10. Instrumentation — minimum record per intervention

```
run_id, iteration, trigger_id
predicate_state_before_tool
predicate_state_after_tool
survived_revalidation      (bool)
model_call_timed_out       (bool)
verdict
injection_tokens
worker_complied_next_action (bool)
run_final_outcome
```

### 10.1 The metric that decides the feature

**Regret: the share of interventions that fired on runs which would have
succeeded anyway.**

A supervisor with good precision on genuinely stuck runs and poor precision
overall makes the system worse while looking busy in the transcript. Measure
pass@1, tokens-to-solve, and the share of runs ending in budget exhaustion, with
the supervisor off and on, against the frozen set.

Converting "spun until the budget died" into an early honest stop is a win even
when it is not a pass — but only if it is measured as such.

---

## 11. Build order

Ordered deliberately so the cheapest step answers the most expensive question.

| Step | Deliverable | Exit criterion |
|---|---|---|
| 1 | Event stream + step ledger | Ledger reconstructs a full run offline |
| 2 | Detectors, **logging only** — no barrier, no model | Run the frozen set; count how often each detector *would* have fired, and on which runs |
| 3 | Barrier + revalidation, release-always | No deadlocks, no measurable latency cost |
| 4 | Supervisor model call + closed-schema parsing | Schema violations < 5% |
| 5 | Injection + pinned block | Injection survives a forced compaction |
| 6 | Transcript pane | Pause state visible |
| 7 | Replay mode | Two identical runs produce identical traces |

**Step 2 is the decision gate.** It answers whether the trigger conditions
correlate with actual failures before any of the surrounding machinery exists.
If detector fires do not correlate with run failure, stop — the effort belongs in
context priming instead, and steps 3–7 are wasted.

---

## 12. Escalation path (defined now, built later)

Decide this before writing the event model, so it does not need rewriting.

Advisory → authoritative, per verdict:

1. `ENRICH_CONTEXT` first — lowest risk, already dispatches an existing path.
2. `BACKTRACK` second — requires a git checkpoint (or worktree) per verified
   iteration. That commit discipline is cheap and useful independently of the
   supervisor.
3. `ABORT` last — requires the loop to accept external termination and to report
   it distinctly from budget exhaustion.

Trigger for escalation: sustained low compliance on advisory `REDIRECT` combined
with positive regret numbers. Not impatience.

---

## 13. Open questions — blocking

1. **Is the worker loop's tool execution already awaitable and cancellable?**
   §2 step 4 and §5 depend on being able to await tool completion without
   polling, and on cancelling cleanly at run end.
2. **Does the compaction step have any concept of a pinned region?**
   §6.2 depends entirely on this. If there is no pinned region today, building it
   is a prerequisite for step 5 in §11 — not a follow-up.

---

## 14. Supervisor configuration

The supervisor gets its own settings block pointing at its own model, parallel to
the existing worker and critic blocks.

### 14.1 Shape

```jsonc
"Supervisor": {
  "Enabled": true,

  // Client — omit Endpoint to fall back to the critic's endpoint
  "Endpoint": null,
  "ModelAlias": "supervisor",
  "MaxInputTokens": 8000,
  "MaxOutputTokens": 1024,
  "Temperature": 0.0,
  "RequestTimeoutMs": 20000,

  // Barrier — see §5
  "BarrierTimeoutMs": 30000,
  "ArmingDeadlineMs": 300000,

  // Refractory — see §4
  "PerTriggerCooldownIterations": 3,
  "MaxInterventionsPerRun": 5,

  // Detectors — see §3, thresholds are starting points only
  "Detectors": {
    "RepeatCall":  { "Enabled": true, "Occurrences": 2 },
    "FileChurn":   { "Enabled": true, "Edits": 3 },
    "FlatVerify":  { "Enabled": true, "Iterations": 4 },
    "SameError":   { "Enabled": true, "Occurrences": 3 },
    "BudgetBurn":  { "Enabled": true, "PercentConsumed": 60 }
  },

  // Mode — see §7 and §12
  "Authority": "Advisory",          // Advisory | Authoritative
  "ReplayTracePath": null           // see §9
}
```

### 14.2 Endpoint defaulting

`Endpoint: null` resolving to the critic's endpoint is deliberate. The earlier
recommendation was to run the supervisor as a second system prompt against the
critic's existing endpoint before provisioning separate weights, because the job
is small-input, small-output and bursty. Defaulting this way means the
cheap path is zero-config and moving to dedicated weights is a one-line change.

Before pointing `Endpoint` at a second vLLM instance on the Spark, verify actual
memory headroom for two concurrent instances alongside the critic's current
allocation. Do not assume the box absorbs it.

### 14.3 Output budget — do not set this small

The closed schema in §6.3 is a few dozen tokens, which invites a cap of 256.
Resist it. Reasoning tokens count against the output budget, so a supervisor that
thinks for several hundred tokens and then emits the verdict gets truncated
mid-schema. The truncation presents as a schema violation and looks like a model
quality problem.

This is the same reason the worker's cap is 4096 rather than 1024. Start at 1024,
log the actual completion token counts, and lower it only against measured data.

Note also that `MaxInputTokens` plus `MaxOutputTokens` must fit inside the serving
window (`--max-model-len`), and that if the supervisor shares the critic's
endpoint they share that window. Raising either value without raising the server's
window produces rejections partway through a run, not at startup.

### 14.4 Startup validation — fail fast

Validate on load, not on first use. A misconfiguration that surfaces at iteration
14 of a benchmark run costs a whole run.

Invariants:

1. `RequestTimeoutMs` **<** `BarrierTimeoutMs`. If the request can outlive the
   barrier, the barrier releases while a call is still in flight and the response
   arrives against a stale ledger.
2. `BarrierTimeoutMs` **<** `ArmingDeadlineMs`.
3. `MaxInputTokens + MaxOutputTokens` ≤ the serving window.
4. `MaxInterventionsPerRun` ≥ 1 when `Enabled` is true.
5. At least one detector enabled when `Enabled` is true.
6. Resolved endpoint reachable, and `ModelAlias` resolves to a served model.

Mid-run unreachability is a different case and is already handled: release
without injection, log a miss (§5).

### 14.5 Log the resolved model, not the alias

`ModelAlias` is indirection. If it is repointed on the server, every
supervisor-on/off comparison in the eval harness silently changes meaning while
the config file still reads `"supervisor"`.

Per run, log the **resolved model identifier reported by the server** plus a hash
of the whole `Supervisor` config block. Without this, §9's replay mode and §10's
regret numbers are not comparable across builds.

### 14.6 Client wiring

Multiple `IChatClient` instances (worker, critic, supervisor) need to coexist and
be resolved by role.

**[VERIFY]** — keyed DI (`AddKeyedSingleton` / `[FromKeyedServices]`) is the
general .NET 8 mechanism, but confirm the current Microsoft.Extensions.AI
registration extension methods and their exact names against the package docs.
Do not take my recall of that API surface as accurate.

Whatever the mechanism, the supervisor client must be a **separate instance**
even when it points at the same endpoint as the critic, so that timeout,
temperature and token caps are independently configurable.

---

## 15. Design decisions summary

| # | Decision | Confidence |
|---|---|---|
| 1 | Deterministic detection before any model call | High — cost and measurability both favour it |
| 2 | Revalidate after tool completion, before deliberation | High — this is the core of the design |
| 3 | Barrier at tool boundary, never mid-tool | High |
| 4 | Hard timeout with release-on-expiry | High — non-negotiable |
| 5 | Advisory-only v1 | Medium — defensible, but weakest verdicts |
| 6 | Inject after tool result, separate user message | Medium — **[VERIFY]** against actual template |
| 7 | Dual write to turn + pinned block | High — highest-risk item if omitted |
| 8 | Closed verdict schema | High |
| 9 | Detector thresholds in §3 | **Low** — starting points only, tune against the frozen set |
