# History

Dated session logs: what shipped, what was decided and why, and what is still
open. Newest first.

The point of this file is resumption. Anything derivable from the source or the
commit log does not belong here — decisions, their reasoning, and open threads
do, because those are what a later session cannot cheaply rediscover.

---

## 2026-12-13 — Three more things the harness knew, and the first run on Qwen4

**Shipped.** The three ticked actions of `docs/retrospectives/retro-20261213-185721.md`, taken on run
`a043c983` - a GlassCoder run with `Qwen/Qwen4-35B-A3B-FP8` as the worker - plus one fix that the
same day's Qwen4 runs asked for.

- **`sweep-declares-what-it-dropped`.** `IUiProbe.ReadAllAsync` returns a `UiSweep`: the capped
  readings and how many reportable controls the window has. A `Window:` line that was capped ends
  `(10 of 20 shown)`; one that was not says exactly what it always said. The same declaration is on
  the list a refused probe step offers.
- **`sweep-names-the-control-kind`.** The walk takes `ControlType.Button` as well as Edit and Text,
  and a button is stated rather than read: `the "7" button`, or `the "7" button (SevenButton)` when
  the application named it. The critic prompt's "labels and box values alike" now names buttons and
  says what a `(10 of 20 shown)` line does and does not establish.
- **`digest-carries-the-clock`.** The retrospective digest prints `- Elapsed:` on the run header,
  the step's wall clock on its heading, and a tool call's duration where it took a second or more.
  No new field: `RunRecord.ElapsedMs`, `StepRecord.StepLatencyMs` and `ToolCallRecord.DurationMs`
  were all already on disk.
- **A tool with no parameters drops what arrives with it.** See below.

**Decided**

- **The cap stays at ten.** The retrospective says to prefer declaring over raising, and with
  buttons in the swept set the cap now binds on any window with a keypad: the calculator reports
  two text controls and eight of its eighteen buttons. That is the intended trade - the line is
  carried in context for the rest of the run - but it does mean a critic still cannot *see* the
  other ten; it is only told they exist. If critics go on refuting over the part not shown, the
  next move is the cap, not the wording.
- **The count walks past the cap, to 200.** Counting is a round trip per control inside a launch
  timeout, so it is bounded, and a window past the bound is reported as "at least 200".
- **A button inside a button's caption is skipped, and so is the window's own furniture.** WPF
  exposes `<Button Content="7"/>` as a Button holding a Text; walking both would print every key
  twice. Buttons whose parent is a title bar, scroll bar, combo box, spinner, slider or split
  button are not the application's and are not reported. This list is from reading the UI
  Automation tree of one WPF window, not from a survey - a toolkit that parents its chrome
  differently will print some.
- **Everything the sweep prints for a button is accepted back.** The first live check printed
  `the "7" button (SevenButton)` and then refused `the "7" button!`, which is the open loop run
  `457867c7` paid four steps for. A button answers to its name, its caption form, and the two
  together.
- **A run with no run record sums its steps and says so.** The sum leaves out whatever ran between
  steps, so it is labelled rather than passed off as the run's clock.

**The Qwen4 worker, and what it does to a tool that takes nothing**

Measured against the Spark (`vllm 0.1.dev26393+gf247de72b`), ten requests per cell, one parameterless
tool: with `parallel_tool_calls: false` and a non-strict schema the server returns an invented
argument ten times in ten (`solution_path`, `solution_name`, `dto`); with the flag unset, or with a
strict schema, it returns `{}` ten in ten. A run of the same goal on the same day opened with `list_projects(dummy)`
and `list_projects(path)`, each refused with the hint "Its parameters are: ." - a refusal with nothing
in it to correct towards. `ToolRegistry.NormalizeArguments` now drops arguments sent to a tool that
declares none: such a call can only mean one thing. Tools with parameters refuse unknown names
exactly as before.

**Open**

- **Is `StrictToolSchemas` reaching the wire?** The worker role has it on, and a strict schema
  does not show the invented argument, yet the run showed it. That points at the flag not arriving
  at the server. Not confirmed - nobody has captured a request.
- **`Reasoning.Level = Medium` is an HTTP 400 on this server** (accepted: `xhigh`, `high`, `low`,
  `off`). `Off` is honoured. The `--arms reasoning` ablation will fail on its Medium arm.
- The seven unticked actions of the same retrospective, the probe step cap first among them.

---

## 2026-08-26 — The supervisor, built up from the pause

**Shipped.** Workplan tasks 89–96, from
`docs/NewFeatures/glasscoder-supervisor-spec.md`: a trajectory supervisor that watches a run for
loops and dead ends and may interrupt it at a tool boundary, built in the order the specification's
own §11 asks for - cheapest step first, and each one useful on its own if the next is never built.

- **89.** An injected `user` message survives compaction. `PinnedMessage` marks it and
  `DigestCompactor` lifts marked messages out of the fold, capped and declaring its drops.
- **90.** `SupervisorLedger` projects a run into what a trajectory judge may read.
- **91.** `RunProgressSentry`'s rules are named and counted, plus two it did not have; the tally
  lands on the run record.
- **92.** `SupervisionBarrier` - arm before the tool, revalidate after it, release always.
- **93.** `ModelSupervisor` - a served role answering in a closed set through constrained decoding.
- **94.** A **Supervision** box on the shell header, read once when Run is pressed.
- **95.** The transcript names the supervisor and the shell shows the pause.
- **96.** `SupervisionTrace`, `ReplaySupervisor` and `SupervisionRegret`, plus a `with-supervision`
  ablation arm.

**A defect found by specifying something else, and it was live**

Task 89 is not supervisor scaffolding. `DigestCompactor` preserves the leading system messages and
the first user message, folds everything older than the recent window into a digest, and that digest
reads `FunctionCallContent`, their observations and the last assistant text - so **a `user`-role
message carrying no tool call was dropped whole at the compaction horizon.** That is every
`RunProgressSentry` nudge and every budget warning: the harness has been telling the model it is
repeating itself and then quietly forgetting it said so, on exactly the runs long enough to need
telling. Nothing measured it, because the transcript records that the nudge was *emitted* and the
assembled context is not what the transcript shows. It would have been shipped a third time as a
supervisor feature.

**Decided**

- **Most of §3 already existed.** `RunProgressSentry` is three of the specification's five
  detectors: `REPEAT_CALL` is the per-step stall rule, `SAME_ERROR` is the failure counter keyed on
  tool and the first line of the error, `FLAT_VERIFY` is the cached-verification and repeated-test
  counters. What it never did was *count*. Naming and counting them changes no behaviour, which is
  what lets the tally be read as evidence about runs that already happened - and turns "do these
  conditions predict failure" into a question answerable against logs already on disk. Only
  `FILE_CHURN` and `BUDGET_BURN` are new.
- **The boundary against code claims is enforced in the projection, not the prompt.** The
  specification argues §1 well and then leaves it to a system prompt, where it cannot live: the
  obvious contents of a step ledger are edit bodies and compiler diagnostics. `SupervisorLedger` is
  an allow-list of fields - a deny-list goes stale the first time a tool is added - and a failure
  arrives as an opaque eight-character signature rather than its text. A path is identity; a path's
  contents are not.
- **The model call moved behind revalidation, and that is the whole economy.** The predicate runs
  twice, and the second evaluation is free: a step that applied a change clears the failure counts,
  the repeat set and the read counts, so a condition armed before the tool ran is frequently gone by
  the time it finished. Both states are recorded, which is what makes "was that intervention
  justified" answerable rather than a matter of taste.
- **The arming deadline is keyed to the tool, not to a constant.** The specification's five minutes
  expires on legitimate work - `launch_app` allows two minutes by its own cap and a cold build over
  a solution outlasts either. The deadline is the in-flight call's own entitlement plus the
  barrier's.
- **A supervisor is a role, not a second client shape.** `ModelRoleOptions` already carries
  endpoint, alias, transport, output cap, temperature, timeout, constrained decoding, reasoning and
  prices, and `IChatClientFactory.GetClient(role)` already caches per role. A parallel `Supervisor:`
  block duplicating the client half would mean two validators, two cost tables and two places to get
  the output cap wrong. An unset endpoint falls back to the critic's, so the cheap arrangement - a
  second system prompt against weights already served - is zero-config. The keyed-DI question the
  specification marked `[VERIFY]` does not arise.
- **The output ceiling starts at 1024, not 256.** Reasoning tokens count against the output budget,
  so a supervisor that thinks and then emits a forty-token schema is truncated mid-schema, and the
  truncation presents as a schema violation and reads as a model-quality problem. The harness
  already detects that shape - `AgentStopReason.OutputTruncated`.
- **Two switches, and they mean different things.**
  `GlassCoder:Supervision:Enabled` supervises *every* run: a configuration lever, hashed into the
  provenance stamp, which is what an ablation arm needs. `AgentRunRequest.Supervised` supervises
  *this* run and is what the header box is. The box is deliberately not in `IConfiguration` - an
  operator's checkbox in there would relabel every arm and make the runs on either side
  incomparable, which is the argument task 85 used to keep Presentation out. The settings belong in
  the hash; the on switch does not.
- **The box is read like the second opinion, not like Presentation.** Read once when Run is pressed
  and recorded on the run record, because supervision changes what the run *does* and a box swapped
  mid-flight would make one run two arms. Unticked at every start: a demonstration is a session and
  an experiment is a run.
- **`REDIRECT` writes a forbidden list into the pinned block; that is the mechanism.** The reason
  string is advice, and advice is not a mechanism. Without task 89 the durable half would have
  evaporated at the first compaction, which is why 89 came first rather than last.
- **The supervisor's message goes after the sentry's nudges**, so a step that fires both organs
  reads as one turn: what was observed, then what it was judged to mean.
- **`RunProgressSentry` is public now**, on the terms `AdvisoryNotices` and `AbandonedIntents`
  already are. Its rules had been enforced for months and exercised only through the loop, which is
  a costly way to hold a threshold to its meaning, and its tally is now part of what a run records
  rather than only advice it gives.

**Three `[VERIFY]` items in the specification, closed**

- The tool-call parser question about injecting a separate `user` message after the tool result: it
  is answered empirically, because every sentry nudge has been exactly that, in production, against
  this template, for months.
- `AsyncManualResetEvent` is not in the BCL - correct, and correct on `net10.0` too. The barrier
  uses `SemaphoreSlim`/`CancellationTokenSource` semantics instead.
- `BindingOperations.EnableCollectionSynchronization` is not needed: `TranscriptViewModel` already
  marshals bus events through a `Dispatcher`, and the pause follows that pattern rather than
  introducing a second one.

**Open**

- **The decision gate has not been run.** Task 91's counters exist and nothing has been backtested
  against the frozen set. If detector fires do not correlate with runs that fail, the machinery
  above them is not earning its place and the effort belongs in context priming instead. Everything
  in 92–96 is off by default in the meantime.
- **The measurement is confounded and says so.** `RunProgressSentry` intervenes on every run,
  supervised or not, so `with-supervision` against `baseline` is supervisor+sentry against sentry.
  Separating them needs a sentry-off arm, which does not exist yet.
- **Compliance is measured by what the next step called**, which is the honest reading but a narrow
  one: a run that complies three steps later is scored as a breach. Worth revisiting once there is
  data rather than in the abstract.
- **`BACKTRACK` and `ABORT` are unavailable**, as advisory v1 requires. `ABORT` is nearer than the
  specification assumes - the loop already terminates itself through `StopVerdict` - and is mostly a
  question of who may call it. `BACKTRACK` needs a checkpoint per verified iteration, which is
  cheap and useful independently.
- **Nothing has been run against a real supervisor endpoint.** Every test here is over a fake
  client; the first live run is where the schema, the latency and the output ceiling meet a server.

---

## 2026-08-26 — Three things the harness knew and never said

**Shipped.** Workplan task 88, from the retrospective on run `60f02f2c`
(`docs/retrospectives/retro-20260826-203504.md`). Its three accepted items are one sentence said
three ways: a fact existed inside the harness, had exactly one reader, and whoever needed it was
never told.

- **A stage report below a substance floor is a failed stage.** `RetrospectiveReviewer` decided a
  stage was reviewed on `report.Length > 0`. Stage 1 of that run read the source, both project
  files, the tests and the whole five-run transcript, wrote *"Here's the review."* as prose the
  harness never reads, and called `StructuredOutput` with `{"report":"Report follows."}` - fifteen
  characters, 94 seconds, $0.8298, persisted as a green stage under the harness's own heading and
  handed verbatim to stages 2 and 3 as evidence. The did-not-complete wording those directives
  already carried never fired. A report now counts as a review only if it could be one: a few
  hundred characters, across more than one line.
- **The no-input launch hedge names the probe that would answer it.** Six launches across five runs
  read *"nothing was typed into it, so this is what it shows at rest"*; the window was driven only
  after the operator typed the words "with random numbers", 33 steps after `launch_app` shipped the
  capability. It now carries the syntax.
- **The run summary carries a ledger of what the run actually executed.** `RunLedger` counts test
  executions and how many were cache hits, launches and how many drove input, and edits applied.
  It appears on the status bar and in the run header of the retrospective's digest.

**Decided**

- **The substance floor keeps the stub rather than replacing it.** The fifteen characters are the
  evidence that the stage went wrong; discarding them is what turned the original diagnosis into a
  hunt through `~/.claude/projects/*.jsonl` matching file modification times. `Reviewed` goes
  false, `Failure` says *"The reviewer returned a placeholder rather than a report"*, and `Report`
  still holds what came back - the same shape task 68 established for a stage capped after
  answering.
- **The floor is not a quality bar.** A short review is a review, and a floor that refused one
  would trade this defect for a worse one: a stage that answered reported as a stage that did not.
  It is the smallest thing that separates a report from a pointer to one, and it says so at the
  call site. The optional re-ask the retrospective offered was not taken - detection is the item,
  and a re-ask spends a stage's ceiling on a guess about why the first answer was a stub.
- **The probe example stays in placeholders.** `probe:"<name>=12; <name>!; <name>?"` rather than
  invented control names, because run 457867c7 was sent `Box=0`, got nothing back, and wrote two
  `x:Name` attributes into shipped markup to make the harness's example true. The sweep prints the
  identities the window actually offers, one paragraph up, and the sentence points at those.
- **Task 70's rule, applied to a success.** "The refusal names the way out" has only ever been
  applied to failures. `[ok]` plus a caveat turns out to be where the harness loses information,
  and it loses it to any model that reads an `[ok]` as a completed step.
- **The ledger is a statement of record, never a gate.** It does not refuse a claim, contradict one,
  or reach the model mid-run. This repository has twice paid for gates that would not concede. A
  run that executed none of these declares nothing rather than three zeroes, and a run recorded
  before the ledger existed says nothing rather than zero.
- **Counted from both doors.** The prompt tells the model not to call `run_tests` itself, so a
  ledger keyed to tool calls alone would report zero executions for a run whose tests ran a dozen
  times - the failure `RunProgressSentry`'s test-outcome rule was rewritten to avoid.
  `VerificationReport.TestRun` is already the ladder's own account of "the rung that ran a suite",
  so both organs count the same event, and `RungResult.Reused` carries the cache hit up.
- **Counted as it happens and persisted on the run record, not derived from the log.** A reused
  answer is distinguishable from a fresh one only at the moment the tool returns it, and the
  transcript's copy of an observation is redacted and capped - so a ledger derived afterwards would
  be a count of what survived the log. `RuntimeEvidence` owns the launch tally because it is the
  organ that sees every launch, the ones it serves from its own memory included; a reused launch
  counts as a launch and never as an input this run sent.
- **`ToolCallRecord.ServedFromCache` and `StepVerificationRecord.RanTests`/`TestsReused` are new
  fields on the log schema.** Written because they are cheap and greppable across runs, and read by
  nothing yet - the ledger reads its own counters. That is deliberate: the transcript is the
  teaching artifact, and a fact the harness acted on that the transcript cannot show is the shape
  of defect this whole entry is about.

**Open**

- The fourth ticked-adjacent item, `model-line-carries-the-reasoning-level`, is unticked in the
  retrospective and unimplemented: `DescribeModels` still hands the reviewer the checkpoint and
  stops, so a process reviewer denied the setting will keep asserting a reasoning level from
  thinking-character counts. Cheap, and worth more than any detector proposed off the same
  evidence.
- The ledger reaches the operator and the retrospective. It does not reach the completion critique,
  which still judges the diff and the tree. Whether a panel handed "3 launches, none of which typed
  into the window" votes differently is a question about many runs, and asking it means recording
  the ledger beside the verdict first.
- Workplan task 87 - the overlay on a monitor at a different scale from the primary - is still
  open and is unrelated to this entry.

---

## 2026-08-26 — A launch somebody can watch

**Shipped.** Workplan task 85: presentation mode. A **Presentation** box on the shell header,
under the second opinion and above Run, that changes three things about `launch_app` and nothing
about what it reports. The window is held up for two seconds after the probe has finished with it
rather than killed the instant there is nothing left to learn; a typed value goes into a box a
character at a time instead of arriving whole between two frames; and the control being touched is
ringed and captioned on screen - *type "100" into Celsius*, *click Convert* - by a transparent,
click-through, never-activated overlay window of GlassCoder's own. The unasked-for sweep is
presented too, so a launch nobody elected to drive is still a launch an audience can follow.

**Decided**

- **The switch is UI state, not configuration.** `IConfiguration` is hashed into the provenance
  stamp so a run's arm is identifiable; a demonstration toggle in it would relabel every arm and
  make the runs on either side incomparable. It lives in `IUiStateStore` beside the recent goals,
  and is remembered across restarts because a demonstration is a session rather than one run.
- **It is live, unlike the second opinion beside it.** Presentation changes the clock and the
  screen, never what the run *is* - the same launch happens and the same sentence comes back - so
  it is the one header control that may be reached for mid-run, which is exactly when a presenter
  wants it. Each launch still reads it once at the top: the clock a launch is given and the pace
  its probe keeps have to be one decision.
- **No input is synthesised.** The typing is `SetValue` one character longer each time and the
  press is UI Automation's own Invoke, so nothing the harness does can land in a window it was not
  aimed at. A real cursor was offered and declined - it is the one piece that would commandeer the
  machine. What presentation *does* take is the foreground: there is no demonstrating a window
  hidden behind the shell that launched it.
- **The linger is measured from the end of the probe, not from the ready signal**, because what an
  observer needs to see is the window's final state - the field just filled in, not the empty one
  it started from. The timeout still owns the clock: a linger longer than it allows is cut short
  and the tree is killed regardless, with a bounded 45s allowance on top of the caller's own
  timeout to pay for the pacing.
- **Reuse is skipped while presenting.** Reuse answers a reader who has already been told what the
  window showed. An audience has not, and a second launch printing "the previous result was reused"
  over a screen where nothing happened is the flash-and-vanish defect one layer up.

**Three defects the running application found and no test would have.** This was built and then
driven against a throwaway converter app with the real tool, which is the whole reason the list
below exists.

- **An unowned modal dialogue was invisible to the probe.** A dialog is a top-level window of its
  own. Owned, UI Automation happens to place it under the owner and a walk from the main window
  reaches it by luck; opened with no owner - `new Window().ShowDialog()`, ordinary code - it is not
  reachable at all, so the sweep reported the *disabled window behind the dialogue* while the thing
  on screen asking a question went unmentioned and every probe step was refused. `WindowPattern`'s
  `IsModal` is the obvious test and it does not work: a WPF `ShowDialog` leaves it false, so the
  first fix was shipped machinery that never fired. It goes by keyboard focus now - what a dialogue
  actually takes, however it was constructed, and where the observer is looking anyway.
- **The highlight strobed.** A repeating key-frame fade restarts at zero every cycle, so the ring
  the observer is meant to be following blinked out entirely once every 1.4 seconds. It fades in
  once and holds; the glow behind it breathes instead.
- **`launch_app` described a launch that typed as untouched.** `Answer=Alex; Ok!` fills a box and
  presses a button, reads nothing because it was not asked to, and came back as *"nothing was typed
  into it"* - a launch that drove an application telling the model it had not touched it. The test
  for having driven something was a value read back, which such a probe never asks for. It is now
  the same predicate the completion critique's own flag used, extracted so the two cannot disagree
  again. Available to any probe that typed without reading since the probe shipped in task 71.

**Later the same day - the overlay would not let the application exit.** GlassCoder was found
alive with no window, answering its message pump, and holding a lock on its own build output so
the next build failed. The cause was the overlay shipped that morning: it was *hidden* between
cues, and WPF's default `ShutdownMode.OnLastWindowClose` counts windows that are **open** - a
hidden window is still one. So after any presented launch, closing the shell left this window
behind, invisible and absent from both the taskbar and Alt-Tab by its own extended styles, with
nothing on screen to close. Proved rather than guessed: a harness that shows a cue, hides it and
closes its main window reports `Application.Windows = 1` and never returns, against a clean exit
with the overlay never built.

It now **closes** the window rather than hiding it, and rebuilds on the next cue - a closed WPF
window cannot be shown again, so every field goes with it. Cheap, because the highlight comes off
twice in a launch rather than once per cue. It is also owned by the shell now, for the case
closing cannot cover: a launch still being presented when the operator closes the window, which
WPF resolves by closing owned windows with their owner. Three regression tests, two of which fail
against the old behaviour.

**What this is not.** Whether the process seen hanging was this defect is not provable: the log
records carry no process id, so an unattributed "Application is shutting down..." three seconds
into that minute cannot be assigned to it or to anything else. Shutdown itself exited cleanly in
five controlled attempts, and the overlay was the only window in the application ever hidden
rather than closed. So the defect is certain and the attribution is not.

**Open**

- **The log cannot tell two instances apart.** §9 asks that a run be reconstructable from the logs
  alone, and two processes writing one daily file with no discriminator is not - it is what made
  the paragraph above end in "not provable". A process-id enricher is a line of Serilog
  configuration and has not been added.
- The overlay spans the virtual screen as one window, so it takes one monitor's DPI. Correct on a
  scaled single display, approximate across two at different scales. Fine for a demonstration and
  worth knowing before anyone tries it on a projector plus a laptop panel.
- The first cue of a session fades in slightly late while the overlay window is created. Every one
  after it is immediate. Pre-creating the window when the box is ticked would fix it and has not
  been done.
- Numbering: `WORKPLAN.md` and `WORKPLAN-glasscontext.md` both reached tasks 77 and 78
  independently, and the second runs to 84. This is 85 to be unambiguous. The two sequences want
  reconciling before the next task is written.

---

## 2026-08-23 — A cut-off reply is not an answer

Run `b1b9763c` (the desktop Celsius↔Fahrenheit task, worker = Qwen3.8-27B-NVFP4 on thebeast,
vLLM 0.27.1) finished **"Completed" after one step with no edits**: 4096 output tokens - the role's
whole `MaxOutputTokens` - spent on step 0, `finish_reason: length`, an empty message, no tool call.
The loop read "no tool call" as "goal met". Not a harness regression: the byte-identical prompt on
the same config hash had answered step 0 with `update_todos` in 777 tokens on 2026-08-21, and a
full default-budget headless run on the same build went 23 steps to a drawn window. The model
sometimes thinks the whole task through before its first call, and at temperature 0.2 with no seed
that is a coin the harness has to be ready to lose. Replayed raw against the server: 4096 reasoning
tokens in 70 s, no content, once out of two tries.

Two things followed. **`finish_reason: length` with no tool call is now a truncation, not a
completion**: the first is nudged once - *decide only the next step, then call exactly one tool* -
and the second stops the run as `OutputTruncated`, with the token count in the error. Checked
before the red-tree challenge and the critique panel, because both are arguments with a claim of
completion and a cut-off reply makes no claim. The same probe run hit the ceiling again at step 22
while answering a 3/3 refutation, so this is a mode, not a one-off.

**The thinking is now on the record.** What those 4096 tokens were was unknowable: every step of
this checkpoint had an empty `ResponseText`, because the reasoning rides in its own field. The
OpenAI client maps `reasoning_content` (older vLLM, SGLang, llama.cpp) to `TextReasoningContent`
and drops `reasoning` - the name vLLM 0.27 uses, and the one thebeast sends - so a pipeline stage
(`ReasoningContentChatClient`, innermost) reads it back out of the raw completion. The step record
carries it as `ResponseReasoning`, capped at 12k characters keeping head and tail (the tail is what
the model was doing when the ceiling stopped it), redacted like `ResponseText`, shown in the step
detail pane. Reasoning is not round-tripped to the server on the next turn, so history does not
grow by it. Not added to the retrospective's run transcript on purpose - that text is a prompt.

Clarified, and worth keeping straight: a **workplan subtask is one full run** - tens of steps under
the ordinary budgets, exactly as a typed goal runs - never one loop step. The runner already does
this (`WorkplanRunner` → `AgentLoop.RunAsync`, `Workplan.MaxStepsPerRun = 30`); the wording in
plans and docs must not suggest otherwise. The desktop app keeps working with no workplan at all.

**Later the same day - the worker's thinking is off.** Alex asked why step 0 had become a
black box that designs the whole application. Not the harness: the system prompt is byte-identical
across all 40 runs since Aug 11. The worker changed on Aug 21 - `spark:8002` (Qwen3-Coder-Next, no
thinking mode; step 0 was 50-230 tokens, 2-7 s, visible text) to `thebeast` (Qwen3.8-27B, thinking
on by default; step 0 was 273 -> 777 -> 4096 tokens, the last twice today). Same step-0 prompt, same
server, `chat_template_kwargs: {enable_thinking: false}`: 1.4 s and 71 tokens to `update_todos`,
against 36.8 s and 2143 with thinking on. The worker is the harness's hands, not its head, so the
switch is off for the worker role - shipped in `config/appsettings.json` and set in the live
settings (`settings.json.bak-20260823` is the state before). A full run with it off: step 0 in
2.5 s, 31 steps, 239 output tokens per step, a drawn window, no reasoning anywhere in the record.

Configuring it exposed that **`AdditionalRequestProperties` never reached the wire.** The OpenAI
client writes the fields it knows and drops `ChatOptions.AdditionalProperties`; the request body
carried `model`, `tool_choice`, `parallel_tool_calls` and nothing the constrained-decoding stage had
added - `guided_json` and `guided_decoding_backend` included - while the transcript's
`RequestProperties` said they were sent. `RequestPropertiesChatClient` (innermost) is the transport:
it patches the server-bound properties onto the raw `ChatCompletionOptions` through the SDK's own
read/write round trip, and leaves the client-side strict key alone. Proven at the socket in
`SeamIntegrationTests`. JSON-valued properties are now recorded as their JSON text rather than as
the name of a type.

**The level is a setting now, per role.** Alex's question - why did 72 seconds of step-0 thinking
buy nothing later - has a precise answer in the record: step 1 received `assistant: '' calls None`.
The design never entered the conversation; reasoning is not sent back by the client and is stripped
from earlier turns by the template, so the model's only memory across steps is what it wrote as
text or a tool call, and at step 0 that was five todo titles. The loop is observation-driven, the
step count is artefacts plus observations (~20-25 for this task at any level), and after step 0
the model thought ~100 tokens a step anyway. Thinking pays where one call produces a judgment -
a critic - not where it produces one tool call. Hence `ModelRoleOptions.Reasoning`
(`ReasoningLevelOptions`): `Level` ServerDefault / Off / Low / Medium / High, with the wire words
configurable in the `ConstrainedDecodingOptions` manner - Off is `chat_template_kwargs
{"enable_thinking": false}`, an effort is `reasoning_effort`, and vLLM 0.27 serving Qwen3.8 wants
`xhigh` for High and refuses `high` with a 400 that lists `low`, `medium`, `xhigh` (measured on the
step-0 prompt: Off 1.3 s / 71 tokens, Low 3.3 s / 183, Medium 2.6 s / 144, default 37-72 s /
2143-4096). `ReasoningChatClient` says the level as request properties - one key, never both, and
a level removes a hand-set value for the other key - which today's transport carries and every
step's `RequestProperties` records. Deliberately not `ChatOptions.Reasoning`: the OpenAI client
would choose the wire string, and that string is the one thing the operator has to be able to
choose. Shipped: worker Off, critic ServerDefault (phi-4 has no thinking mode; the reasoning arm
set is where a thinking critic's level should be measured, not guessed).

**And the rest of it, the same evening.** The role card has a Reasoning group: the level as a
combo, the wire words beside it, and Test now has a fifth rung that sends the level the way a run
would and quotes the server - live against thebeast, `xhigh` reads "accepted High (35 completion
tokens, and the answer carried reasoning)" and `high` reads the server's own "Unexpected reasoning
effort high. Supported types are xhigh (default), medium, and low." The bare Completion rung
learned that a thinking model spends a 16-token probe thinking and stopped calling that "no text".
`RunMetrics` carries `ReasoningCharacters`, `ReasoningSteps` and `ReasoningLevel` (characters,
because the server's usage does not break reasoning tokens out and an estimate would look
measured); the Metrics tab groups by Reasoning and shows Steps and Thinking columns; the transcript
row has a Thinking column - `12.0k cut` is what run b1b9763c's step 0 now reads as. And the Lab has
the `reasoning` arm set: off / low / medium / high / server-default, each naming the worker's level
and moving nothing else. `glasscoder ablate --arms reasoning` fills the table the hypothesis is
waiting on.

**The transcript file says it, twice.** Alex: the transcript the retrospective reads must carry the
reasoning settings. Every `StepRecord` and the `RunRecord` now carry `ReasoningLevel` (the name) and
`ReasoningRequest` (the words it went out as - `chat_template_kwargs={"enable_thinking": false}`,
`reasoning_effort="xhigh"`, null when nothing was said), read off the pipeline stage the way the
checkpoint is read off the server: what the run was asked *then*. The digest renders a `Reasoning:`
line in each run header (level, words, characters thought over how many steps, how many steps the
ceiling cut), a `thinking:` line per step - with the head and tail of the thinking where it was
the whole output - and one flag at the top when runs in a session were at different levels, beside
the one about different models and for the same reason. The plain-text transcript names the level
and each step's thinking. Checked on a live run: both records in the JSONL carry it.

**Open, and load-bearing:** `ConstrainedDecoding.StrictToolSchemasPropertyName` defaults to
`strictJsonSchema`, and Microsoft.Extensions.AI 10.8.1 reads `strict` - probed at the wire: with
`strict` the tools go out `"strict": true`, with the shipped default they do not. The "highest-ROI
reliability fix" (CLAUDE.md section 6) has been off. Not flipped here: strict schemas change what
vLLM's grammar backend accepts, and that wants a run of its own, not a one-line default change
made on the way past.

Also open: whether temperature 0.2 is the right setting for a thinking model - Qwen's own thinking-mode
recommendation is warmer - is an ablation arm, not a harness change. And the ceiling itself: 4096
was raised from the shipped 1024 for this model; a cap-hit is now a recorded stop either way.

Open, and found only because the reasoning is now readable: probe run `6c0e598f` looped 43 times on
*"maybe the verification tool is compiling the file in isolation"* - and it was right to be puzzled.
`create_file`'s pre-write compile check refused its `MainWindow.xaml.cs` with `CS0234: 'Controls' does
not exist in the namespace 'System.Windows'` in a `UseWPF` project; the same bytes written by hand and
built with `dotnet build` give 0 errors. A false negative from the in-memory Roslyn check on WPF
projects, reproducible from the scratch repo; not chased in this session.

---

## 2026-08-17 (evening) — The success side gets consequences

Run `31983adb`'s retrospective, all three ticked items. That run is a clean instrument — 21 steps,
no failures, no retries, no refused writes, every edit landing first try — which is what makes its
finding readable: **a harness whose facts are all correct and whose consequences are all optional.**
Six times in twenty-one steps it said something true and load-bearing, attached to an `[ok]`, and
nothing happened. Every consequence mechanism this repository has built is keyed to failure. The
generalisation from 2026-08-15 applies with the door named: *a mechanism keyed to the shape of the
run that revealed it goes blind the moment the same fact arrives by a different door* — and here
the door is **success**.

**The panel can see that nobody typed anything.** Run `31983adb` was refuted 3/3 for never
launching, launched at step 18, and the launch summary said in plain text *"nothing was typed into
it, so this is what it shows at rest"*. Step 19 read that back as "the application is working
correctly", step 20 escalated it to a verified feature list, and all three critics accepted — one
reasoning explicitly from "displays the required UI elements" — over a goal whose verb was *press
Multiply*. The button was never pressed by anyone, in the app or in a test, and the previous run's
report records the same un-pressed-button refusal being outvoted 2-1. Occurrence three.

The gate the critique rung enforced was *did a launch happen*, so once one existed it opened. This
is the same correction made on 2026-08-15 one door over, where the panel had to infer a missing
launch from a line that was not there: **a hedge inside a summary is not an absence the panel can
see.** `RuntimeEvidence` now carries whether any launch drew a window and whether any of them put
text in or pressed something, and the completion evidence says so. Deliberately **not** the
auto-launch item, which stays open: a launch did happen here, and auto-launching would have produced
the same at-rest snapshot eleven steps earlier and the same acceptance.

A read does not count as touching it. `Set` and `Invoke` change the window; `Read` leaves it exactly
as it was found, which is the same evidence about the product as never having asked. Derived from
the readings rather than from the script alone: a successful `Set` or `Invoke` is the one reading
that comes back `Ok` with nothing read back, because the probe returns what it saw only for a read.

**`update_todos` strikes the ladder-restating item instead of naming it.** On 2026-08-15 (night)
this was deliberately a naming and not a refusal, because *"a refusal spends a step on the rewrite
this is preventing"*. Run `31983adb` is the first live test of that trade and it lost: the same
sentence came back verbatim at steps 0, 3, 6, 10 and 14, the item was never edited, and at steps 15
and 16 the agent discharged it literally by re-running verification that had passed automatically
since step 2. Five bookkeeping steps plus two redundant verification steps — **a third of a 21-step
run** — against the one rewrite step the naming was protecting.

The third option was in neither half of that trade: accept the plan, drop the item, say which one
was struck and why. No refusal, so no step goes on a rewrite; and the item cannot be discharged
later because it is no longer there. Struck before anything counts, so the plan the run carries, the
counts it reports and the transcript's rendering all agree. The model may re-add it and it is struck
again — this is a strike, not a memory. **The schema was not touched**, so no prompt budget moved.

**And notices that ride on a success are counted.** `AdvisoryNotices` is the refusal ledger's
transpose: keyed on `(source, subject)` and never on the sentence, three consecutive emissions about
an unchanged subject make it unanswered, and a source that speaks with nothing to say answers it —
the same contract the suite notice uses. One line to the completion panel and one on the run record,
in `AbandonedIntents`' shape. **A notice, never a gate**: this repository has paid twice for gates
that would not concede, and a repeated advisory is weaker evidence than a red tree.

Wired at the two sources that actually repeated: `update_todos` (both clauses) and the layout note
on `create_file`/`edit_file`. Note the interaction with the item above — the ladder item is struck
now, so that clause can only repeat if the model keeps re-adding it, which is a different and more
interesting signal than the one this run produced.

**Open, from the same report and deliberately not built.** The `double`-typed operand properties
that put the string→number boundary inside WPF's converter are a design call with no harness signal,
and inventing a detector for it is what §18a forbids. The four unticked items stand: the launch
sweep settling the static clipping notice, harness-performed edits reporting their substance inline
rather than pointing at the change log, "projects but no solution" stated the way an empty solution
already is, and warnings saying what moved. The `PropertyChanged`-with-no-consumer notice is Optional
by its own author's reasoning — one occurrence, and this run's bindings were built in code-behind
where a XAML-only scan would not have seen them.

1,098 tests green.

---

## 2026-08-17 (afternoon) — A settings section nothing read was a settings section every save deleted

Reported from use: the retrospective finished, and the button that writes the work order stayed
greyed out. It was not about that run. **It has been greyed out since 2026-08-09 20:11, for every
run**, and the evidence was sitting in the operator's own settings directory.

`RetrospectiveWriter.CanWrite` is false when `GlassCoder:Retrospective:HarnessRepoPath` is empty,
and the tooltip says so. The setting *was* there — `settings.json.bak-20260809b`, the backup taken
before that evening's save, holds
`"HarnessRepoPath": "C:\\Users\\AlexVinckier\\Dropbox (Personal)\\repos\\GlassCoder"`. The file
written by that same save has no `Retrospective` section at all.

**The cause is one missing line in `GlassCoderSettings`.** That class is the model the dialog reads
and `UserSettingsStore.Save` serialises over the whole file, and its own doc comment promises that
*"a new option shows up in the file and round-trips correctly the day it is added"*. It had no
`Retrospective` property, so every save wrote a file without one — silently, since the section is
only reachable by hand-editing and nothing in the UI showed it going. `FileReview` had the same
hole from the other side: the property existed and `ReadFrom` never bound it, so a save wrote
defaults over whatever was in the file. Both are now read; the Git section was fixed for this
exact reason once already.

**The guard is the point, not the two lines.** `Every_section_on_the_settings_model_is_read_back_from_configuration`
walks `GlassCoderSettings` by reflection, writes a marker into each section's own `SectionName` key,
and fails naming any section `ReadFrom` did not bind. Confirmed against the defect: removing the
`Retrospective` line fails the guard and the round-trip case together. A section this method skips
has no symptom until a feature stops working weeks later, which is exactly how long this took.

**The operator's live file was repaired** — `HarnessRepoPath` set to `C:\repos\GlassCoder` (the old
value pointed at the Dropbox copy, which has since moved), with `settings.json.bak-20260817` beside
it. Nothing else in the file changed.

**Still open.** `HarnessRepoPath` has no editor in the Settings window — it is set by hand or not at
all, which is why nobody saw it disappear. The round-trip now holds either way, so an editor is a
convenience rather than a fix. Worth noting too: with the path empty, the harness stage was also
running without `--add-dir` onto GlassCoder's source (`RetrospectiveReviewer.cs:193-195`), so its
reports were produced under a narrower grant than intended.

---

## 2026-08-17 (later) — A retrospective is named for when it was taken, on the operator's clock

Reported from use, and both halves are about who the name is for.

**The run id is out of the work order's file name.** `retro-4bf2eaeb-20260817-083729.md` is now
`retro-20260817-083729.md`. Those eight characters of hexadecimal were the one part of the name a
reader could not date, order or recognise, and the file says which run it judged three times over —
`runId:` and `file:` in its own front matter, and the heading on its first line. The reports folder
had already dropped it for the same reason on 2026-08-11; the file beside it had not.

**Both timestamps are local now.** The folder (`.glasscoder/retrospectives/20260817-101734`) and
the work order agree, and both read as the wall clock the operator took the retrospective by rather
than an hour or two adrift of it. Taken through `TimeProvider.GetLocalNow()` and
`TimeProvider.LocalTimeZone`, never `DateTimeOffset.ToLocalTime()`: the zone is then part of what a
test controls, so the two new cases assert a `+02:00` name from a UTC instant and mean the same
thing on any machine. `FakeTimeProvider` defaults its zone to UTC, so every existing folder-naming
test still asserts exactly what it did.

**Decided: the front matter stays UTC.** `takenAt:` and `reviewedAt:` are instants a machine reads
back; the name is a label a person reads in a listing. One change, one audience — mixing them would
have made the file disagree with itself.

**The cost, written down rather than discovered later.** A local name stops sorting as instant order
across a daylight-saving fall-back, and folders written in UTC before today sort against local ones
as if they were the offset later. `Load` keys on the run id in the front matter and only uses the
name to prefer the newer of two matches, so the worst either can do is offer the wrong one of two
retrospectives of the same run taken within two hours of each other.

Existing files are left as they are — history is what those names record. `ReviewActionFile.SuggestFileName`,
which names a *file review's* output in the workspace, still stamps UTC; it was not in the report and
is untouched.

---

## 2026-08-17 — The counter that watched the tool the model was told not to call

Run `d92c189b`'s first High item, unimplemented until now, and run `4bf2eaeb` is what it cost to
leave it. `RunProgressSentry.ObserveTestOutcomes` counted a repeated failing suite only when the
result arrived on an invocation named `run_tests`. Since 2026-08-09 the system prompt tells the
model not to call `run_tests` itself; since 2026-08-15 `update_todos` tells it not even to *plan*
one. **The harness moved the fact to the other door and left the counter watching the first one.**

Two runs on record, both spent on the same wall:

- `d92c189b` steps 22, 23 and 26 — three byte-identical failing climbs, an `[STAThread]` guess and
  a package guess between them, and the agent reached this nudge's own conclusion unaided at 26.
- `4bf2eaeb` steps 27, 29, 40 and 48 — the same `3 of 8 tests failed` list four times. The run
  called `run_tests` three times all told (19, 22, 56) and every one of them was green, so the
  counter it fed never left zero while the counter that mattered had no input at all.

**The climb now says which suite it is an account of.** `RungResult.TestTarget` carries the
resolved project, because the ladder resolves that target itself — the request it is handed names
no project — so a report was the only account of a test run that could not say which run it was
about. `VerificationReport.TestRun` is the rung that actually spent a process, and `AgentLoop`
hands it to `ObserveVerification` beside the flags it already passed. One counting seam,
`RecordTestOutcome`, fed by both organs on identical terms: keyed on (target, first line), a green
for the target ends the streak, a different failure starts a new one.

**Decided: a rung that verified nothing is not an outcome.** `Unverified` is the ladder's own word
for "this ran no test", and no test is not a different result from the last one — it is the absence
of one, so it neither starts a streak nor ends one. The `run_tests` path would have read a clean
0-test run as a green and cleared the count; the two now disagree deliberately, and the ladder's
side is the honest one. `TestTarget` is set only on the branch that spent a process, so the two
early returns cannot leak in through the report.

**The nudge stopped naming the caller.** It opened `run_tests has returned the same failing
result…`, which after this change would describe a call the model never made — the sentence has to
be true whichever organ ran the tests, so it says *the tests have*. Result text, not schema; no
budget moved.

**Open, and the next question in the same family.** The streak still ends on any green for the
target, and that is exactly how `4bf2eaeb` would evade it even with this landed: it deleted the
failing file at step 36, took the green, re-created the same three failures at 40, deleted again at
52. The count reaches 2 twice and never 3 — the same shape as the `dotnet_project` failure counter
that reset four times on honest applied changes in that run. **Every counter that resets on
progress needs to say which progress it is entitled to reset on**, and for this one the question is
what a green earned by deleting the failing test is worth. `red-says-whether-it-moved` (the failing
rung saying whether the failure set is the same one) is the cheap half and is still unticked.

1,079 tests green.

---

## 2026-08-16 — The retrospective looks at the session, not at the last run

Reported from use: a session of several runs produced a `transcript.md` holding only the last one.
The digest was selecting `request.RunId` out of the transcript bus and discarding everything before
it, so a retrospective on three runs' work was written from the third.

**Why that is worse than lossy.** An operator rarely gets there in one go — they run, read what came
out, sharpen the goal, run again — and the shape of that loop *is* the process review's subject. A
stage 2 that cannot see runs 1 and 2 cannot report that the session took three attempts, or that run
3's goal was a repair of run 1's output, or what the operator had to supply between them. It answers
"how did this go" with the most flattering slice of it, and reads as a clean short run.

**`ITranscriptBus` gained `Runs`.** It kept `Steps` and `Reviews` and only *announced* runs, so
anything reading the session back after the fact — which is exactly what the retrospective does — had
nothing to head an earlier run with. Now kept for the life of the session and dropped by `Clear()`
with the rest, which is what bounds a session.

**The digest renders every run, oldest first**, each under its own header with its own goal, its own
stop reason and its own plan, numbered `Run k of N`, with the run the retrospective was taken on
marked — it names the reports and the work order, so it has to be findable among the others. Steps
carrying the `no-run` placeholder (a commit or a rating between runs) get a section that says what
they are rather than being dressed up as a run; they are not asked whether they planned.

**The cap stayed where it was and became a session budget.** `MaxTranscriptCharacters` is unchanged
at 40,000: per-run it would have been 120,000 for three runs, and stage 2's window would have gone
on it. Each run's header is always written — a run reduced to its header still says it existed — and
the remainder is split between the step blocks in proportion to their size, unspent budget flowing
on. Every drop is still declared.

**Stage 1 was widened with it, deliberately.** `DescribeChanges` filtered the change log by the same
single run id. Left alone, stage 1 would have reviewed the last run's diffs while stage 2 read three
runs of steps, and stage 2 is told to connect what the run did to what the code became — the mismatch
would have manufactured findings. It is now scoped to the run ids this session actually saw, not to
everything the change log holds, because that log outlives the session.

**Still open.** A retrospective offered on a cold start still has no steps to digest: `RecallLastRun`
reads the last `RunRecord` out of yesterday's JSONL, but the bus is empty, so the digest correctly
says "no steps were recorded for this run in this session" and stage 2 works from the code review
alone. `TranscriptReader` can already replay a log file into runs; wiring that in when the bus is
empty is the fix, and it is untouched here.

---

## 2026-08-15 (night) — Two test oracles, one job each

The `able-to-see` and `distinct-tests` work orders, combined. The first was already fully
implemented; what was left of it was one unticked leftover worth doing. The second is four items
about the same shape one organ over: **a signal standing in for the thing it is not.** A launch that
only watched standing in for "the window is right"; a ticked plan and a green rung standing in for
"the goal is met".

**The plan stops impersonating the oracle.** Run `e426f418`'s plan closed with *Build and run
tests* - work the ladder had done after every applied change since step 2. The agent read the first
non-empty green as that item, ticked 5/5, and claimed the goal on the next step; the critics then
asked for a launch the plan had never contained. Three changes to `update_todos`: the schema says
not to plan a build or test step and to plan what verification cannot see; a complete plan says in
its own summary that this is not evidence the goal is met; and an item whose whole title restates
the ladder is named once per call. Whole titles only - *"Build the settings dialog"* is the job, not
the ladder's job - and never a refusal, because a refusal spends a step on a rewrite, which is the
waste being prevented.

**Decided: the system prompt was not the place.** The operator's `%APPDATA%` copy shadows the code
default and already says *"applied changes are verified for you… call build or run_tests yourself
only when nothing verified your last change."* The run obeyed that and planned the build anyway.
The rule belongs on the tool the model is writing into, not in a prompt it has already read. The
Low item that would have added the clause to `AgentOptions.SystemPrompt` is declined for the same
reason it was flagged: dead text on this machine unless the shadow is edited too, and the shadow is
the operator's file.

**Paid for, as the standing rule requires.** `update_todos` grew 174 characters and the default
profile had 49 of headroom. Dropping *"Break a multi-step task down before starting"* - decomposition
is what a model does with a plan tool unprompted - covered part of it; the rest came from two more
descriptions that were describing their own return value: `grep`'s *"returning matching lines with
their file and line number"* and `run_tests`' sentence about `listOnly`, which the `listOnly`
parameter says one line further down. No ceiling moved.

**The test rung asks the finer question now.** The gate shipped this afternoon asked whether a
project references a test framework; steps 5 to 12 of `e426f418` had an xunit project whose first
test arrived at step 12, so the answer was yes eight times over and `dotnet test` was spawned each
time to report that it had discovered nothing. It now asks whether any source declares a test, and
says which of the two facts is true. **The check fails toward running the tests**: an unreadable
file, an unlisted attribute, an unusual spelling - all answer yes and the process runs exactly as
before. A missed skip costs seconds; a wrong skip hides a red suite.

**And `launch_app` takes a directory that holds one runnable project.** Occurrence four - `ae72c5ad`
step 10, `dd11ef7c` step 19, `457867c7` step 24, and the same shape as `dbaa0580`'s MSB1011 - one
step every desktop run. Several runnable projects still refuse and name them; a directory with
nothing runnable says that, rather than pointing at `list_projects`, which would list projects none
of which can be launched.

Run `29356042`'s retrospective, all five ticked items. Its own summary of the pattern is the thing
worth keeping: **a mechanism keyed to the shape of the run that revealed it goes blind the moment
the same fact arrives by a different door.**

`AbandonedIntents` was built four days ago from a run whose step 2 asked for a root solution, was
refused, and never came back. This run asked at step 1, was refused, created one at the root at
step 2 - and `add_to_solution` was never called, so no entry ever opened, while the successful
`new_solution` closed the refused one's. The repository shipped `MultiplyApp.slnx` containing
`<Solution></Solution>`, where `dotnet test` runs zero tests and exits 0. The harness could compute
that fact all along: `ListProjectsTool` has said *"an empty solution builds nothing"* since it
gained the warning, behind a call the run had no reason to make. The sentence now lives on
`ProjectLocator` with one author, and the completion panel and the run record get it whether or not
anyone asks.

**The sweep can see clipping now, which it had been claiming for weeks.** `XamlNotices` told this
run at step 7 that *"compile and tests cannot see clipping; launch_app can"* - and `launch_app`
read `AutomationId`, `Name` and `ValuePattern` and never touched geometry. Six recorded instances
of a model-facing sentence asserting a capability the harness lacked, and this one was aspirational
rather than stale, which misleads exactly as well. `Walk` already held the live element, so it now
reads `IsOffscreen` and compares each rectangle with the window's. Against a window deliberately
too short for its content:

```
Window: … FahrenheitTextBox? → "" (outside the window);
        ResultTextBlock? → "the result nobody can see" (outside the window).
```

That is `ea9a1f66`'s defect - a result field below the bottom of its own window, past a green
build, green tests and 100% tool-call validity - caught by the harness for the first time. It does
not replace the human oracle task 65 fell back to; it makes the cheap half automatic. The critic
prompt's *"pixels, layout and clipping are nobody's to prove here"* boundary stays put: supply the
fact first, move the boundary afterwards, in that order.

**Three smaller ones, all renderers.**

- **The launch summary leads with the sweep.** `Probe:` came first, so at step 19 a probe for a
  name that does not exist printed ten offered identities and pushed the at-rest window past where
  the digest truncates - both reviewers of that run reasoned from the surviving half. The sweep is
  evidence about the product; the probe line is a record of what was asked. And the offer list now
  carries what each control holds, which the walk was already holding and discarding: a bare list
  of names is the shape of input that invites a reader to fill in what it remembers writing, which
  is what the model did when it narrated an "Invalid input" no control was showing.
- **`verified nothing (0 tests)`**, not `passed (0 tests)`. This file's own argument - a reader
  stops at the first line when it is reassuring - applies to the first *word*. The process review
  of this run built a section on four `passed (0 tests)` lines while the model was being told, one
  call away, that the climb verified nothing. One state, one sentence, in the one place the words
  are chosen.
- **A green says when the count did not move.** Step 16 said it would add a UI test, step 17
  applied a refactor, the rung said *7 tests passed* - the same seven as step 13 - and step 18
  offered "UI integration" as evidence of adequacy, which two panels accepted. `TestCountMemo` is
  run-keyed on the `FileReadMemo` pattern, and the clause lands after the count, never inside it,
  so the sentry's first-line keying is untouched. Stated as the count and not as a conclusion: a
  rewritten test keeps the number and the harness cannot tell those apart. This is the fifth axis
  of a class already closed on four others, and the generalisation is now written down - **every
  green should say what moved since the last one.**

**Open**

- The culture-sensitive parse (`"6.5"` under `CurrentCulture`, which is 65 on this operator's own
  `nl-BE` machine) is invisible to a single-machine loop by construction, and the probe reproduced
  the assumption rather than testing it. Left unticked as the retrospective proposed: a real risk,
  not a harness defect, and the most expensive item on that list.
- `launch_app` is still elective. This run measured the cost more precisely - one refutation cycle
  plus four steps, not a whole run - which is an argument for the fix, not against it.

The operator found the workspace after a clean: `src` and `tests` swept, and `MultiplyApp.slnx`
still at the root, naming projects that no longer existed. Clean's doc comment said a run's output
lives inside the writable folders "and nowhere else" - true when it was written, and false since
2026-08-11 admitted a short list of files at the workspace root. The button never caught up.

A stale solution is not litter. It is what a `build` or a `run_tests` at the root resolves to, and
an empty one runs zero tests and exits 0 - which reads as green and verifies nothing, the exact
trap `dotnet_project`'s own refusal warns about.

**Decided: solutions, and not the rest of that list.** The guard admits eight root patterns, and
the first instinct was to sweep all of them - which is what the code did until
`Clean_empties_the_writable_roots_and_touches_nothing_else` failed on a deleted `README.md`. That
test has encoded Clean's boundary since the button existed, and it is right: a README, a
`.gitignore` or a `Directory.Build.props` left behind costs the next run nothing and may be the
operator's, while a solution decides what the next build points at. The sweep filters the guard's
own list down to the solution patterns, so the two cannot drift apart, and the confirmation names
the file before it goes - it is the one part of the sweep that reaches outside the granted folders.

Every transcript this harness has ever written said `Plan updated: 3/5 complete` and never once
what the five were. The plan is the only thing in a run the agent writes about the whole job rather
than about the step in front of it, and three retrospectives in a row reasoned about planning
behaviour - authored before the first observation, never absorbing a failure, five of twenty-two
steps spent on bookkeeping - from a ratio.

`RetrospectiveTranscript` now renders it after the goal, from the last `update_todos` observation,
which is the harness's own record of what it accepted. With the step numbers, because they carry
the question the reviewers kept asking: a plan written at step 0, before any tool has reported
anything, and never touched again is a different object from one that learned something. Re-rendered
from run `dbaa0580`'s own log:

```
Written at step 0, last updated at step 14 (4 updates), 3 of 3 complete.

- [done] Create WPF application with XAML and code-behind
- [done] Create unit tests for conversion logic
- [done] Build and verify application and tests
```

Three of three complete, and the third item is "verify application" on the run that never launched
it. A run that never planned says so in one line, for the same reason every other absence in this
digest is stated rather than left to be inferred.

**And every update shows the plan as it then stood**, under the step that wrote it, with what that
update moved: `plan (2 items moved), 1 of 3 complete`. The section at the top is where the run
ended up; a reader of step 10 wants what the run thought the job was at step 10. The same run again:

```
### Step 0 · worker · continued
- `update_todos` [ok] Plan updated: 0/3 complete.
  - plan (first written), 0 of 3 complete:
    - [to do] Create WPF application with XAML and code-behind
    - [to do] Create unit tests for conversion logic
    - [to do] Build and verify application and tests
```

Three items, written at step 0 - before `list_projects` returned at step 1 - and never one item
longer for the rest of the run. That is the observation three retrospectives made by inference; it
is now on the page. An update that moved nothing says `plan: unchanged` rather than reprinting the
list, because a re-announcement is a fact about the run and not a second copy of it; an emptied plan
says `emptied`; and a payload the digest cannot parse says so instead of reading as a run that never
planned.

---

## 2026-08-15 (last, later) — The panel could not see an absence

Run `dbaa0580`'s retrospective, all six ticked items. The run looks like the efficiency win the
last entry was chasing — 20 steps, 144k tokens, 3/3 accepted, no thrash, 100% tool-call validity —
and it is not one. **The application was never launched.** Zero `launch_app` calls in the run
window, so the whole 2026-08-15 sight investment sat behind a call the model does not make. Cheap
because it never looked.

**The decisive eleven seconds.** At `17:22:27Z` the completion panel accepted 3/3, every lens
citing build and tests. At `17:22:38Z` the post-run reviewer — same critic role, same three lenses,
same finished work — refuted 3/3, every lens naming the missing launch. The prompt was never the
problem: it already treats a missing launch as grounds to refute, and the later panel proves the
critics act on it. The difference is that `CritiqueCompletionAsync` appended runtime evidence when
there was some and **said nothing at all when there was none**, so the completion panel had to
infer an absence from a line that was not there. It now says so, in one sentence, when the
workspace holds something runnable — the only renderer of a fact that already exists, and silent
for a library, where a critic demanding a launch would be the deadlock this panel's wording has
twice been shaped to avoid.

**The harness broke its own build and then blamed the code.** A failed WPF markup pass leaves
`*_wpftmp.csproj` behind; the next `build` over that directory answered MSB1011 — *more than one
project here* — about a project the harness itself had created, and the run spent three steps
reading source for a compile error that was in no file. Thirty-one kilobytes of machine-specific
paths shipped in the deliverable. `BuildTool` now sweeps the scratch spelling
`ProjectLocator.IsScratch` already knew, scoped to the directory it built and never the target it
was asked for, and MSB1011 gets the named remedy MSB1003 was given after run `e8f9186a`: which
projects the folder holds, in the message the model is already reading.

**Three more things the same run establishes**

- **A failed build was a successful outcome.** `BuildTool` never passed `outcomeOk: false` in any
  branch while `run_tests`, `launch_app` and `dotnet_project` all did, so three failed builds
  reached `RunProgressSentry` and `AbandonedIntents` as three successes. `ProcessOutcomeTests`
  states the rule once over every tool that relays an exit code, so the next one is compared
  against a rule rather than against whichever neighbour its author read.
- **`error MSB4018:` was the whole message.** The raw-tail fallback fired only on zero parsed
  errors, so one diagnostic that said nothing beat an output that said everything. The test is now
  whether anything parsed carries a message, not how many things parsed.
- **The digest dropped what the model actually read.** `ToolCallRecord.Result` is the observation
  the model acted on, and this run's process reviewer argued that a build step "returned strictly
  less information" than the one before it while the MSB1011 diagnostics sat in that payload the
  whole time. It is `[ModelFacing]` now and renders on calls whose outcome failed - which is the
  one conditional rendering the invariant allows, and the condition is written down where the next
  reader will find it.

**Open**

- **The root cause is untouched and unticked.** `launch_app` is elective, and across three runs the
  model called it once, under duress. The work order's own Medium item — the loop launching what it
  built, once, before the completion panel — is the mechanism version of everything above. The
  absence line makes the panel able to *ask*; it does not make the evidence exist.
- The WPF suite could not run in this batch: the application was open and holding its own output.
  1,029 → the four other suites are green at 915; `GlassCoder.Wpf.Tests` needs a re-run once the
  app is closed.

---

## 2026-08-15 (last) — The sweep worked, and then it was the thing in the way

Run `457867c7` is the live test the previous entry asked for, and it passes. The unasked-for sweep
fired at step 25 and reported two empty boxes; two of three critics refused at step 26 **quoting
it**; the run found the real defect — markup bound to nothing while the tests drove a ViewModel the
window never displayed — fixed it, proved the fix with a typed probe at steps 35-37, and was
accepted 3/3 at step 39. `CompletionCritiquePanels: 2, CompletionCritiqueRefusals: 1,
CompletedOverRefutation: false`: refuted, repaired, accepted, for the first time in the recorded
history. It ran on the *old* critic prompt, so the readback alone was enough.

It cost 40 steps against `dd11ef7c`'s 22, and `dd11ef7c` shipped a broken application the panel
accepted 3/3. That is the trade. Eight of the extra steps were the harness's own fault, and this
entry is those eight.

**A question switched the sweep off.** `asked ? RunAsync : ReadAllAsync` meant the launches where
the window had just been rewritten were the launches that read least of it: steps 35-37 typed into
one box and never looked at the rest. Both now run on every launch, reported as `Probe:` and
`Window:`, with a third hedge for the strongest case there is - a window read *after* being driven.

**The address space was editing the product.** The probe resolved `AutomationId` and accessible
`Name` and nothing else, so at steps 30-33 the run guessed `Box=0` three times, read its own file,
and added two `x:Name` attributes to shipped markup for the sole purpose of being addressable. The
sweep had been printing an identity for unnamed controls all along - `the box after "Celsius:"` -
that the prober could not accept back. One walk now serves both, and a failed lookup answers with
the identities the window does offer instead of a dead end. Driven against a WPF window carrying no
`x:Name` anywhere: `the box after "Celsius:"=100` types, `the box after "Fahrenheit:"?` reads back
`212`. Nothing had to be added to the application to make that work.

**Decided**

- **A positional address may type, not only read**, but only when it names exactly one control.
  The hazard was never the heuristic - it is an ambiguous match typing into a control nobody meant,
  and that is checkable. Refusing writes would have left the model still adding `x:Name` attributes
  to type, which is the whole defect.
- **An unnamed empty box is addressable and reportable.** The walk dropped controls with neither
  name nor content as "not a fact"; a real window said otherwise on the first try - an empty box is
  what a fresh window is made of and what a probe types into. Only a *static* label with no text is
  nothing.
- **A step that typed says it typed.** `FahrenheitTextBox=32 ok` at step 35 was a write reported in
  the shape of a readback that proved something - two of those in one line read as a demonstration
  of a conversion that had not been demonstrated. It renders `(typed, not read back)` now.
- **The example names went.** The parameter description said `'Box=12' types, 'Btn!' clicks` and the
  run sent `Box=0` three times. Placeholders that could be mistaken for control names cost four
  steps and two attributes in someone's product.

**The panel sees every launch.** `RuntimeEvidence` was a slot: the run demonstrated three
input/output pairs and the panel that judged it was handed the last one. It keeps four, oldest
dropped first, deduplicated, and a memo-served relaunch does not arrive twice. `CriticEvidenceTests`
is the invariant that generalises it - one sentinel per evidence source, asserting each reaches
`CritiqueAsync` - verified by making the store behave like a slot again and watching it fail.

**Two smaller things.** `XamlNotices` reads a window and its code-behind as a pair and asks the
question no rung asks: this window sets a DataContext and binds to nothing, so what it shows and
what a test of that object covers are two different code paths - the exact state `457867c7` held
green for eleven steps. And the test rung stops paying a process to be told a testless tree ran no
tests: it reads the project files instead, six times cheaper on the scaffolding steps, and stays
`Unverified` so nothing reads as a pass.

**Open**

- `Text#0`-style labels are positional and shift if the tree changes. The `the box after "X"` form
  is stable enough to drive; the indexed form is a last resort and is only ever a read.
- Declined again, and now on their third occurrence between them: `launch-app-resolves-a-directory`
  (step 24 cost a step, as it did in the two runs before), the tests-never-subscribe and
  numeric-binding notices, and `probed-values-already-asserted`. The last carries the sharpest
  observation in the file even so: the run proved 0/32 and 100/212 - the round numbers its suite
  had already proved - while the defects that survive are a formatting one and a desync on bad
  input, which are precisely what a window shows and a test cannot.

---

## 2026-08-15 (later still) — Sight, not sentences

Run `dd11ef7c`'s retrospective, triaged rather than implemented: two of its nine recommendations
plus one invariant. **The probe shipped four hours earlier was tested by this run and failed the
test** — not because it was wrong, but because it was optional. The model had it, had written the
window an hour before, had a goal about two values agreeing, and called `launch_app` with two
arguments; the tool reported that a window drew while that window showed `0` beside `0`. Confirmed
from the run's own JSONL before acting, as the retrospective asked: its launch logged through the
probe-era template, `Probed: 0`.

**`launch_app` reads the window whether or not it was asked to.** `IUiProbe.ReadAllAsync` sweeps
`Edit` and `Text` controls, capped at ten, bounded by the same clock, and the result goes into the
summary, into `RuntimeEvidence`, and in front of the completion panel. Against that run's own
application it now reports `the box after "Celsius:"? → "0"; the box after "Fahrenheit:"? → "0"` -
which is the defect, stated by the harness, with nobody having asked.

**Decided**

- **The sweep does not silence the hedge; it narrows it.** An asked-for probe typed something and
  read the answer, and drops *"whether the window is right still needs eyes on it"*. A sweep reads
  the window **at rest** - a fact about the product, not evidence it is correct - and says so:
  *"nothing was typed into it"*. Silencing the hedge on every launch would have been the same
  overclaim this repository has now fixed four times, one layer out.
- **Tree order is reported as tree order.** That run's XAML carries no `x:Name` on anything, so
  `AutomationId` is empty and *"Edit#2 reads 0"* is a fact nobody can place. The label beside it is
  the only identity the window offers, so the reading is *"the box after Celsius:"* - checkable,
  and not a claim about labelling that nothing established.

**A refused call that never came back is named at completion.** `AbandonedIntents`, keyed by run and
by tool-plus-operation, opened when a call fails and closed when the same key later succeeds. One
line to the completion panel and one on the run record. Step 2 of `dd11ef7c` asked for a solution
at the root, was refused with a filename, a tool name and an ordering, and never asked again; the
repository shipped without one, `dotnet test` from the root answers MSB1003, and the run finished
green. This is 2026-08-09's *"no message had anywhere to be recorded as outstanding"*, generalised
from suite notices to refusals. Step 19's refuse-then-repair leaves no trace, which is the point.

**The dropped hint shipped as an invariant, not a patch.** `[ModelFacing]` marks the fields on
`ToolCallRecord` that the harness showed the model, and `RetrospectiveDigestTests` populates every
marked field with a distinct sentinel and fails the build if the digest loses one - so the *next*
dropped field fails too, whatever it is called. Making it pass carried `ToolError.Hint` up through
`ToolInvocation` and rendered it on its own line, and it immediately caught a second case: the
failure detail was being shadowed by the summary. Shadowing is now legal only when the two are the
same sentence.

**Declined, and the rule written down.** Seven recommendations were refused as messages: a critic
prompt clause, two strings naming the probe, an eighth sentry special case, a prompt-only planning
change (dead text anyway - `%APPDATA%` shadows the code default), a directory-resolution
convenience, and a citation requirement. `CLAUDE.md §18a` now states the triage rule so it is not
re-argued per work order: no sentences unless they are the only renderer of an existing fact, no
capability the model must elect, no gates, no sentry counters without a live run that spun on that
shape. **The reliability work is done; what is left is sight.**

**And then the critic prompt, which was the half that made the sweep worth anything.** Declined at
first on the reasoning that adding a sentence is what the new rule forbids - wrongly, because the
sentence already there read *"It cannot see what is on the screen or interact with it"*. That is not
an undervaluation, it is a denial of two capabilities the worker has, and the fifth recorded
instance of a prompt outliving the task that falsified it. The clause now says what a launch reads
back, tells critics to judge the values on a `Window:` or `Probe:` line against the goal, and keeps
the boundary that is still true: pixels, layout and clipping are nobody's to prove here. The
retired sentence went into `ModelFacingPromptTests`' denial list, which was checked by putting it
back and watching the build fail.

Trimmed twice on the way in. The proposed clause carried a worked example - *0 next to 0 on a
converter is a refute* - which teaches one run's defect rather than the rule that covers it. And the
"the worker could have read and did not" condition is stated against **what the evidence says**,
never against a belief about the host: a machine with no automation client says so in the launch
summary itself, and a critic demanding a readback there would be back to the deadlock this prompt
exists to prevent. `CriticPanelTests` went with it - it had been pinning *"drew a window"* as the
ceiling of what a worker can establish, which is how a test becomes the next carrier of a claim its
own prompt has outgrown.

**Open**

- The sweep is Windows-and-desktop only, like the probe it extends.
- Untested against a live panel. The next WPF run on `GlassCoderTest` is the real question: does
  `Window: … → "0"` reach the critics, and do they refute 0 beside 0 on a converter.

---

## 2026-08-15 (later) — The rung that types, and three sentences the harness wrote

Run `ae72c5ad`'s retrospective, all six ticked items. Three of them were strings the harness itself
wrote; the fourth was the thing those strings kept apologising for.

**`launch_app` grew a probe, and the refutation it could never answer is answerable.** Task 71
shipped the tool knowing it topped out at *a window drew*, and said so. Three runs later the
refutation — *runtime evidence only proves a window drew* — was still correct and still
unanswerable, while every defect in `ae72c5ad`'s code review was thirty seconds of typing away. The
tool now takes `probe`, a `';'`-separated line: `Celsius=100` types, `Convert!` clicks,
`Fahrenheit?` reads back. It runs in the gap between `ReadyWhen` saying yes and the kill —
`ProcessRunRequest.OnReady`, awaited, bounded by the same timeout, swallowed on failure — and the
readback goes into the summary, which is what `RuntimeEvidence` hands the panel. Driven against
`ae72c5ad`'s own converter it reports `CelsiusTextBox=100 ok; FahrenheitTextBox? → "212"`.

**Decided**

- **One string, not a list of objects.** The parameter costs 268 characters on every request of
  every run, and an array-of-objects schema would have cost several hundred more. Three verbs fit
  in one sentence; `PromptBudgetTests` records what was cut to pay for it, and no ceiling moved.
- **A new project, `GlassCoder.Tools.Windows`.** The managed UI Automation client sits behind
  PresentationCore, and `ArchitectureTests` asserts Core and Tools carry no UI dependency. Not a
  file in `GlassCoder.Wpf` either: this is a harness capability that happens to need a desktop.
  The console host does not register it and says *no UI probe is available on this host* rather
  than reporting a window with nothing in it — watched-and-saw-nothing against never-looked, one
  level up.
- **The hedge is conditional now.** *Whether the window is right still needs eyes on it* is honest
  about a launch that only watched and an understatement over a readback of the field the
  refutation was about. It stands down exactly when something was read.
- **A probe that throws is a reading, not a failed launch.** Recorded in the tool rather than left
  to the runner's swallow, because a silent probe is the one outcome this must never report.

**One renderer for the verdict, and a test that says so.** `Retrospective.cs` rendered
`verification: passed at UnitTests` over a rung that had recorded finding no test, which is why
both reviewers of `ae72c5ad` reported the harness as passing a test gate in a workspace with no
tests. That was the third instance of the shape — the model-facing header on 2026-08-09, the
critique tally on 2026-08-11 — each fixed where it was found, none of the fixes stopping the next.
`VerificationVerdict.Describe` is now the only place the words are chosen, and a source scan fails
the build on a surface that maps the pass flag straight onto the word for a pass. The scan found a
**fourth** instance nobody had reported: `TranscriptViewModel`, the operator's own transcript.

**Two sentences stopped overstating what the run had.** The advisory concession said *the compiler
and test results above remain the authority* whatever the climb did; over an `Unverified` report it
now names the compiler and says no test verified the change, and over a climb that never reached
the tests it does not mention tests at all. And the refutation-recovery message stopped prescribing
a launch the run had already made: with runtime evidence present it says the panel read that result
before refusing, and asks for the probe or for code instead. Same correction as 2026-08-11's
orphan-type notice — a remedy the harness can see is spent is worth one step and nothing else.

**A repeated launch is marked `reused`, and the critique is finally counted.** `RuntimeEvidence`
memoises on project + applied-change count + probe text, so `ae72c5ad`'s step 15 would now come
back flagged rather than byte-identical and unremarked; the sentry has counted that flag since
2026-08-11. And `RunMetrics` carries `CompletionCritiquePanels`, `CompletionCritiqueRefusals`,
`CompletedOverRefutation` and `UnverifiedVerifications` — "completed over a unanimous refutation"
has happened in `216360bf`, `d5edbc59` and `ae72c5ad`, and until now could only be established by
reading three transcripts by hand.

**Open**

- The probe is Windows-and-desktop only. A console-host run says so; it does not acquire the rung.
- Not re-run end to end through the loop: the probe was driven against the real application
  directly. The next live run on a WPF goal is the actual test of whether the model reaches for it.
- The three unticked items from this retrospective (the rating strip's caveat, `launch_app`
  resolving a directory to its one project, and the build-warning oracle label) are untouched.

---

## 2026-08-15 — Twenty prompts remembered, not one

The goal box remembered exactly one prompt. It now keeps the last twenty, newest first, in a
picker above the box; the newest still pre-fills on start, so nothing about the old habit changes.

**Decided**

- **The ordering rule lives in `PromptHistory`, not in the store.** Newest first, no duplicates
  (a re-run moves its prompt up rather than repeating it), twenty at most. The registry store and
  the test fake both call it, so a test cannot pass against a kinder set of rules than the app's.
  Ordinal comparison: two prompts differing only in whitespace are two prompts to the model, so
  collapsing them here would offer a list entry that is not what ran.
- **`RecentGoals` is a `REG_MULTI_SZ` under `HKCU\Software\GlassCoder`**, and the old `LastGoal`
  value is read as a one-entry history on first start and then retired — an upgrade keeps its
  prompt. `ArgumentException` joined the swallowed failures on write, because `MULTI_SZ` cannot
  hold an embedded NUL and a pasted prompt is not ours to vet. Losing the pre-fill still beats
  interrupting a run.
- **The picker returns to no selection, and the reset has to be *posted*.** A source change raised
  inside a binding's own target-to-source push is ignored by the binding engine: assigning it
  directly left the combo box showing a selection the view model no longer held, and — since a
  control whose selection never changes raises nothing — the same row picked a second time would
  have silently done nothing. Verified in the running app through UI Automation, which is the only
  place the difference is visible; the view-model test passed either way.
- **Picking clears the box before it fills it**, so a half-typed goal cannot end up spliced onto a
  remembered one. That is two `Goal` notifications on purpose, and the test asserts the pair.

---

## 2026-08-11 (later) — A signal cheaper to satisfy than the thing it stands for

Run `46231701`'s retrospective found one property behind four incidents: **a sentence can be made
to stop being true more cheaply than the thing it describes can be made true** — and in the worst
case the harness supplied the cheap route in the sentence itself. Five ticked items, all
implemented.

**The orphan-type notice stops prescribing its own shortcut.** Clause two used to end *"if the
product duplicates that logic rather than calling it, have it call this instead"*. At step 21 the
agent did exactly that — one line in a click handler — which moved `MultiplicationService` into
`Survey.ProductIdentifiers` and silenced the clause while the parse, format and error branches it
had authored stayed unreachable by any test. A remedy the detector can see satisfied costs one
line and buys nothing. The clause keeps the diagnosis and now names the trap instead.

**Three model-facing strings stopped denying `launch_app`**, and a test now stops the seventh.
`XamlNotices` (which fired in this run, after which the app was never launched in 26 steps),
`AgentLoop`'s refutation-recovery instruction, and `ToolRegistry`'s no-shell message, which
asserted flatly that launching was never the model's to do. A fourth, weaker instance in
`XamlNotices` went with them. `ModelFacingPromptTests` scans the source of `GlassCoder.Core` and
`GlassCoder.Tools` for the phrases and fails on a hit — a text scan and not reflection, because
not one of the six lived in a reflectable field. **Consequence for later comments: they cannot
quote the banned phrases.** A guard that skips comments is a guard with a place to hide.

**The run digest stopped misleading its own reader.** `accepted 1/3` — the word and the ratio
disagreeing — is what a process reviewer of this run read as a contradiction and reported as one.
It renders `accepted (1 of 3 refuted)` now, and each vote carries its stance (`[evidence: refuted]`),
so the dissenting lens is findable. A critic that never answered reads `no answer`, not
`accepted`.

**The path guard admits a short list of root-level artifacts.** With `WritablePaths: ["src",
"tests"]` and task 73 correctly refusing a solution below the root, *no solution at all* was the
only reachable state — `dotnet test` from the root had no target and `ProjectLocator`'s
root-solution branch had been unreachable for months. `WorkspaceOptions.WritableRootFiles`
defaults to solutions, `.gitignore`, the `Directory.*` property files, `global.json` and
`README.md`. File names, never directories, so the root stays closed to source; `.editorconfig`
and `NuGet.config` are deliberately absent, since one can switch analyzers off and the other can
move where packages come from. Task 73's hint asks the guard rather than assuming, so it flipped
to *"create it at the root instead"* with no change of its own — the mechanism working as
designed. One real bug fell out: the symlink-escape walk climbed past the workspace into the user
profile for any root-level path, so it now stops at the repository root.

**The sentry counts cache-served verifications.** Task 74 made the redundant step cheap and left
the redundancy: steps 18, 22 and 23 re-asked a question the cache had already answered. At the
second consecutive one with nothing applied in between, one nudge — naming what is *not* verified
rather than what has been re-confirmed. Keyed on a `reused` flag carried on the observation's wire
shape beside `outcomeOk`, never on the sentence the tool prints. `RunMetricsCollector` also
stopped throwing on a payload that is not the object it expected; metrics are a bystander and must
cost a missing number, never the run.

**Retrospective folders are named `yyyyMMdd-HHmmss`** (operator request, same convention as the
work-order file beside them). A run id sorted by hexadecimal accident and said nothing about when.
Since the folder can no longer be computed from the run id, each stage's front matter carries
`runId:` and `Load` scans newest-first for it; folders named after a run id still load, because a
rehydration that only understands the new layout loses the history somebody kept. A second look at
a run no longer overwrites the first.

Left unticked and unimplemented, as the work order intends: notice-cleared-without-a-test-change,
absent-runtime-evidence-is-stated, untestable-handler-notice, xaml-handler-declared-notice,
exact-float-equality-notice, todo-items-name-their-evidence, annotate-benign-template-warnings.

---

## 2026-08-11 — "ModelError" named the stop and hid the cause

Run `71b16c1d` stopped at step 7 with `ModelError` after six clean steps: scaffold up, `ViewModel.cs`
compiled, plan 1/5. The cause was a dead worker — `spark:8002` refused the connection while the
critic on `:8003` kept answering, so the vLLM worker process had died and the box and the tunnel
were both fine. **Nothing in the transcript said any of that.** The stop reason was a category, the
`Error` field was `ex.Message` with no endpoint attached, and the endpoint that failed was sitting
in the configuration the loop had already read.

**`ModelCallFailure.Describe` now writes the sentence**, in `GlassCoder.Models` beside
`IModelConnectionProbe` and for the same stated reason: a closed port, a name that stopped
resolving, a client timeout, a rejected key, an unserved alias and a 400 from the server's own
validator are one enum value and six different fixes. It reads the exception chain from the inside
out — socket error first, then a cancellation that is the client's own clock, then an HTTP status
from `ClientResultException` or `HttpRequestException` — and pulls the server's own words out of
the response body, since that is where a vLLM 400 keeps the actionable half (`{"message": …}` and
`{"error": {"message": …}}` both).

The message now reads, verified against a closed port through the real host binary:

> The "worker" model call to http://127.0.0.1:1/v1 (alias 'worker') failed after 8.2 s: the host
> answered but nothing is listening on that port, so the connection was refused. The network is
> fine and the model server is not: start the server for this role, or point the role at one that
> is running. [SocketException/ConnectionRefused: No connection could be made…]

**Four surfaces stopped printing the category alone**: the run-stop log line, the host's console
summary, the WPF status bar (which wraps, so there is room), and the transcript footer. Each already
had the text and none of them showed it. The sentry's `RepeatedToolFailure` and `Stalled` messages
ride the same field, so they surfaced too.

Deliberately not done: **retry, fallback and resume.** One throw still ends the run — the transport
retried four times inside those 8.2 s and the loop waited for none of it, there is no `worker-remote`
to fail over to the way `critic-remote` exists for the critic, and the next attempt restarts from an
empty plan against a half-built app. A run should not die of a five-minute server restart, and today
it does. That is the open thread.

---

## 2026-08-09 (last) — The notice layer was finished and the consequence layer was empty

Run `4c7de12b` was the first with the step-cost work live, and it did what it was built to do:
24 steps against 25, **174s against 229s**, `launch_app` reporting `window=true` after **685 ms**
instead of sleeping out ten seconds, and a completion panel that **accepted 2/3** where the run
before it was refuted 3/3 twice for want of exactly that evidence.

Its retrospective (`docs/retrospectives/retro-4c7de12b-20260809-191609.md`) found something
sharper than a list of defects. **Every message this harness has built worked. None of them had
anywhere to be recorded as outstanding.** Task 66's suite notice fired twice, was worded well,
reached the critics, and moved nothing. Five ticked actions, all implemented.

**The model-facing verdict stops saying "passed" over a rung that verified nothing.** The logger
one call away already said `passed (0 tests)` to the operator; the model got the flatter
rendering four times in that run, and the first line is where a reader stops when it is
reassuring.

**A suite notice now reaches `RunProgressSentry`.** `RungResult.Noticed` beside the existing
`Unverified`, through `VerificationReport` and `ObserveVerification` into a sibling of the
red-tree pair: one push-back at the first stop, then the run finishes with *"Completed over an
unanswered test-suite notice"* in the record.

**The worker's completion summary is no longer filed under `Evidence:`.** `ICriticPanel` takes a
`claim` parameter rendered under its own heading saying what it is. It sat one line below a system
prompt telling critics to judge only the evidence in front of them, and run `4c7de12b`'s two
accepting critics reasoned from it.

**The critic prompt stops denying `launch_app`.** Third recorded instance of a prompt asserting a
limitation a later task removed.

**Terminal control sequences are stripped where both streams are collected.** 21 of them reached
the model in that run; step 9's Compile-rung failure summary was *nothing but* escapes, so the
model was told verification FAILED and given no legible cause.

Plus two from reviewing the run directly, neither in the retrospective's ticked set:

**`ProjectLocator` ignores `*_wpftmp.csproj`.** The strange file in the test workspace was WPF
markup-compile scratch left by a build that died, and it cost step 18: `build src/MultiplyApp`
returned `MSB1011: this folder contains more than one project or solution file`, and step 19
repeated the build with an explicit path. **`BuildCache` says what it was asked for and what it
held**, at Information, with the key.

**Decided**

- **The notice is a challenge, never a gate.** This repository has paid twice for gates that
  would not concede (`5c071f37`, `a408b61b`), and a suite notice is weaker evidence than a red
  tree: it says the tests may be testing the wrong thing, which the model is entitled to dispute.
- **A notice is cleared by the next climb that has nothing to say, not by the next green climb.**
  Otherwise the one rung that raised it is outvoted by every rung after it, which is how it came
  to move nothing.
- **`*_wpftmp.csproj` is filtered rather than reported.** No caller wants one - not the build
  target resolver, not the owning-project lookup, and not the analyzer deciding whether implicit
  usings are on, which would otherwise read a 31 KB fully-expanded scratch project to answer a
  question about the real one. Run `4c7de12b` escaped that by luck: `'.'` sorts before `'_'`.
  This repository's own `.gitignore` has carried a rule since 2026-08-04; nothing in the harness
  knew.
- **The cache logs at Information, not Debug.** The shipped level is Information, so a Debug line
  is a line that does not exist on the machine where the question gets asked. Its absence cost two
  investigations: a miss looked identical to a cache nobody had asked, and the two miss reasons
  need different fixes - an empty cache means something invalidated it, a populated one means the
  caller named a target nobody built.
- **Two of the retrospective's own corrections were checked and stand.** Step 2's refusal was
  correct rather than a misread, and `ProjectLocator`'s root-solution branch genuinely cannot fire
  under `WritablePaths: ["src","tests"]`.

**Open**

- Six unticked items remain in that file, deliberately: MSB1011 getting the MSB1003 treatment,
  `list_changes` disclaiming what it does not see, the zero-match refusal consulting the read
  memo, the root-solution carve-out, skipping the UnitTests rung when no test is declared, and
  `update_todos` echoing an outstanding notice.
- **The build cache is still unproven.** Its zero-hit day now has an explanation and a fix, and
  the run since has neither confirmed nor refuted it: the model's two builds named targets the
  ladder had not built, which is a correct miss. The next run's log will say plainly - grep for
  `Build cache HIT`.

---

## 2026-08-09 (later) — Two steps the run did not need, and a reference set read 450 times

Sizing a move from the DGX Spark to an 8×RTX PRO 6000 server turned into a measurement of where
run `16febe5e`'s 229 seconds actually went. Decode scales with memory bandwidth, about 6.6× - but
only part of a step is decode, so the honest end-to-end figure was ~2.5×, with a hard ceiling
near 3.4× until the non-model half of a step gets cheaper. **Two of the cheaper things were
built.**

**The system prompt no longer tells the model to run build and run_tests before finishing.**
That instruction predates the ladder verifying applied changes, and it is why steps 21 and 22
existed: step 20's edit had already passed Compile, Analyzers and UnitTests, and the next two
steps asked the same two questions of the same untouched tree. `BuildCache` makes the answers
cheap; it cannot make the steps free, and the model round trip against a re-sent prompt is the
expensive half.

**`RoslynCodeAnalyzer` caches the assemblies it scavenges from `bin`**, keyed on path, write time
and length - the key `CachedTree` already used for syntax trees, one line above.

**`launch_app` waits for a window instead of sleeping out its timeout.** `ProcessRunRequest`
gained `ReadyWhen`, a predicate over the child's process id that the runner polls and that ends
the wait early; `IWindowPresence` answers it from `Process.MainWindowHandle`. Measured against
the real `MultiplyApp`: **904 ms, against the 10,000 ms this used to cost every single launch.**

**`BuildCache` had never been read. Not rarely - never.** Both runs on 2026-08-09 record zero
hits between them, a day after task 74 shipped it. `IChangeLog.Update` raises `Changed` for any
write to a change including a purely bookkeeping one, and `AgentLoop` ends every verified step by
writing the ladder's summary back onto each applied change *at the status it already had*. That
lands milliseconds after the ladder's own Compile and UnitTests rungs have filled the cache, so
it was emptied every step, all day. It now ignores a change re-announced at its existing status.

**`run_tests` passes `--no-build` when the same target already built clean.** `--no-build`
implies `--no-restore`, so one flag is the whole saving, and the ladder is the case that pays:
its Compile rung builds the target its UnitTests rung is about to test, moments earlier.

**Host `dotnet` commands keep MSBuild resident.** Measured interleaved against `MultiplyApp` so
neither arm got the warm disk: **a no-op incremental build goes from ~980 ms to ~400 ms.**

**Decided**

- **The instruction was replaced, not deleted.** "Trust the automatic verification" alone would
  have been wrong: the `UnitTests` rung reported *unverified* ten times against passed five on
  2026-08-09, because a rung that runs zero tests is not a green one. The prompt keeps the manual
  route for exactly that case - nothing verified the change, or the verification said it verified
  nothing.
- **The user settings file had to be edited too, and this is the second time.** `Agent.SystemPrompt`
  is set explicitly in `%APPDATA%\GlassCoder\settings.json`, so the code default is dead text on
  this machine. Backup at `settings.json.bak-20260809b`.
- **The stated reason for `CreateFromImage` was wrong, and the test said so.** The claim was that
  `CreateFromFile` memory-maps the assembly and would leave every DLL under `bin` locked, breaking
  the next build. Flipping the implementation back proved otherwise - Roslyn shares the file for
  write and delete, and the test passes either way. `CreateFromImage` stayed on a narrower
  argument: a cached entry outlives the compile that made it and should own its bytes rather than
  depend on a file the build may replace. The test is kept as the invariant, no longer as a
  discriminator, and it says so.
- **The saving was a tenth of what was claimed, because the wrong rung was blamed.** The Compile
  rung's 1,925 ms is `dotnet build` through `BuildTool`; the Roslyn analyzer is the *Analyzers*
  rung at 188 ms. Measured with the framework references pre-warmed: 163 DLLs / 9.8 MB goes 66 ms
  → 8 ms, and 450 DLLs / 87 MB goes 139 ms → 12 ms. Tens of milliseconds a compile, scaling with
  the bin, and worth most on the `LocateInReferences` path a CS0246 storm hammers.
- **The readiness predicate is over a process id, not a window.** `ProcessRunner` also runs builds
  and test suites and has no business knowing what a window is, so the platform half lives behind
  `IWindowPresence` - which is also what lets a test say "the window appeared after 400 ms"
  without a desktop to say it on.
- **`launch_app` starts the application's own executable rather than `dotnet run`.** The window
  belongs to whatever process draws it, and under `dotnet run` that is a grandchild whose handle
  this never sees - so the polling would have reported "no window" for an application that drew
  one immediately. Matched by name, `<project>.exe` under `bin`, because that folder is full of
  other projects' apphosts; no match falls back to `dotnet run`, which is what task 71 shipped.
- **Watched-and-saw-nothing is said differently from never-looked.** A launch with no executable
  to find never polls, and claiming "it never drew a window" there would manufacture evidence
  against a change that may be fine. Three summaries, not two.

- **"Seed the cache from the ladder" was the wrong fix to a real problem.** The ladder already
  fills it - its rungs call `BuildTool` and `RunTestsTool`, which own the cache - so the plan was
  to build something that existed. What the logs said, and the source did not, was that the cache
  was being emptied immediately afterwards. **Grep the logs for the mechanism actually firing
  before designing around where it does not.**
- **The invalidation filter is on the transition, not on the status.** Deciding which statuses
  touch the working tree would have meant assuming something about every tool that writes one; a
  change re-announced at the status it already carried moved no bytes whatever that status says,
  and everything else invalidates exactly as it did before. Conservative in the direction that
  matters: a missed hit costs seconds, a stale hit costs correctness.
- **`--no-build` rebuilds and retries once if the run executed no tests.** That is the single
  failure the optimisation can manufacture - the cache says the target built, its output is not
  where the runner looked - and it would surface as a test failure, which is the most misleading
  shape it could take.

- **The MSBuild server went on `LocalCommandExecutor`, not in `SandboxOptions.Environment`.**
  That list is handed to `DockerRunSpec` and nowhere else, so setting it there would have
  configured the one place a resident server cannot exist: a container built fresh per command.
  It is also applied only when the command is `dotnet` - an environment variable handed to `git`
  or to a model's shell command is a side effect nobody would think to look for.
- **The 7.9-second first build nearly killed it, and was an artefact.** The very first
  server start on this machine cost 7,896 ms, which would have meant a break-even around thirteen
  invocations and a net loss for any single run. It did not reproduce: after
  `dotnet build-server shutdown` a cold start costs 1,092 ms against 989 ms with the server off.
  **One measurement was nearly enough to reject a good change.**
- It stays switchable because it leaves a ~170 MB MSBuild process alive holding handles under the
  workspace, and `BuildTool` already carries a bounded retry for lock flakes from things that do
  exactly that. If those get worse, `Sandbox:UseMsBuildServer` is the first thing to turn off.

**Open**

- **The zero-hit finding is the one to re-check after the next live run.** Everything above is
  argued from logs and unit tests; whether the cache now actually serves a build is a thing only
  a run can say. Grep the next transcript for "unchanged since the last".
- **Nothing here has been measured against a live worker**, and the prompt change is the kind that
  only a run can judge. The next run is the test.

---

## 2026-08-09 — The retrospective was taken, thrown away, recovered, and then acted on

The first whole retrospective ran on the evening of 2026-08-08 and **the operator saw two thirds
of it**. Stage 3 read the harness for five minutes, called `StructuredOutput` successfully at
20:30:37.643 - a full report and nine priority-ordered recommendations - and `ClaudeCliSession`
discarded every word six-tenths of a second later, because the process exited 1. The exit was
`--max-budget-usd 2` against a session that had spent about $5. What the log said about it, in
full, was `The CLI failed with exit 1: `.

Neither half of that was a token limit, which is what it looked like. The run itself completed
cleanly at 28 steps / 267k.

**The report was recovered by hand** from the CLI's own session log - Claude Code keeps every
session at `~/.claude/projects/<slug>/<sessionId>.jsonl`, and the answer is the record whose
`attachment.type` is `structured_output` - and written into
`.glasscoder/retrospectives/d5edbc59.../` in the shape `Load` rehydrates from. Its nine
recommendations, plus the two defects the incident itself exposed and the MCP thread, became
workplan tasks 68-76. **Twelve of the fourteen open tasks were then implemented.** 889 tests
green, from 840, on branch `work/retrospective-backlog`.

**Settings changed first, because two of them made the feature untestable.**
`Retrospective:MaxBudgetUsd` 2.00 → 8.00, `HarnessRepoPath` set at last, and
`FileReview:Bare` true → **false** - tested directly against the CLI, which answers
"Not logged in · Please run /login" and exits 1 under `--bare`, so the file review would have
failed on every press since task 43.

**Decided**

- **A capped session keeps its answer, and the salvage is deliberately asymmetric.**
  `structured_output` only exists when the model answered in the requested shape, so it is an
  answer whatever ended the session. `result` is not: an unauthenticated session writes its
  complaint there and sets `is_error`, and the obvious reading - "keep it if there is a result" -
  would have filed a broken login as a review. `result` is trusted only when the CLI stopped
  itself at a ceiling.
- **Three premises in the retrospective's own report were wrong, and checking them made the
  fixes smaller.** It claimed `run_tests` throws away the failing assertion's expected/actual; it
  does not - `TestRunResult.Output` carries a tail. The gap is one level down, in the ladder's
  rung summary, which is the path an inline `edit_file` verification reports through. **A
  retrospective is evidence, not a verdict: check the citations before implementing from them.**
- **`launch_app` runs through `IProcessRunner`, not `IDesktopShell`.** The plan named the wrong
  seam - `IDesktopShell` is in `GlassCoder.Wpf`, and a tool in `GlassCoder.Tools` cannot reference
  the UI layer without inverting the dependency direction task 1 set.
- **For a desktop app, still running at the timeout is the success case.** A WPF application never
  exits on its own, so surviving the clock is "started, drew its window, did not fall over". Read
  the usual way round, every working app reports as a failure and every instant crash as a pass.
- **The critique fingerprint is over the evidence, not the diff.** The diff always moves between
  panels - run `d5edbc59` changed two XAML attributes - so a diff-based hash would have called
  that new evidence and said nothing, which is the exact case worth naming.
- **MCP registration starts without the server and registers late.** Preferring the recording
  *forever* was the trap the old blocking call existed to avoid; preferring it *while refreshing*
  is not, because the refresh is what breaks the loop.
- **`dotnet_project` refuses a below-root solution instead of warning about it.** The warning was
  correct, arrived in the same response that created the thing, and was read past. Its hint now
  checks whether the root is writable first - under the default `src`/`tests` set, "create it at
  the root instead" is advice the guard refuses.
- **Tasks 48 and 53 were closed as bookkeeping, not work.** Both already carried written
  decisions - 48's estimate literally reads "2d, or a decision not to" - and both went on being
  counted as five days of open work. A decided question that reads as an unmade one gets
  re-argued.
- **Task 38 was left open on purpose, and it is the only one.** Its arms exist; its remaining
  bullets are `glasscoder ablate --arms capabilities` against the Spark and the reading of what
  comes back. Its acceptance says "measured JSONL evidence, not just code". Marking it done
  because the arms compile would be the precise failure the retrospective was written to catch.

**Two latent defects surfaced while testing rather than while designing.** The `edit_file`
diagnosis reached past the end of its own array when every line of the target appeared but the
block did not - `IndexOutOfRangeException`, reachable by any target ending in a newline whose
lines all appear somewhere. And a failed CLI session was recorded as having cost nothing, which
is most of why the original incident was hard to trace to a budget at all.

**Closes an item this file parked.** The 2026-08-08 entry below logged run `122e11c6`'s
`edit_file` refusal - *"None of its lines appear in the file"* - as "two wasted steps,
self-recovered, one occurrence. Watch rather than fix." Run `d5edbc59` is occurrence two, same
steps 9-12, same escape into a whole-file rewrite, and this time the rewrite is where nine unused
`using` directives came from. By this repository's own decision rule that made it a fix.

**Open**

- **Nothing here has been run against a live worker.** Tasks 60 and 61 are built and deliberately
  unmeasured; task 38 is unstarted for the same reason. `--arms retrieval` and
  `--arms capabilities` over the nine fixtures is the work, and it is hours of the Spark.
- **Task 60's fixture choice is a prediction.** The task asked for the two candidates to be
  settled by running each against the worker with retrieval off and keeping whichever it got
  wrong. If `baseline` passes `suite-09-bounded-channel` unaided it measures nothing and must be
  swapped for the `IAsyncEnumerable` candidate - one arm on one task to find out.
- **The cold-start recall on the Retrospective surface has no tests.** The seam it crosses is the
  file system and the dispatcher, and the honest cover is a fake transcript directory.
- Branch `work/retrospective-backlog` is six commits ahead of `main` and unpushed.

---

## 2026-08-08 (mcp, later) — The switches become visible, and the screen gets a judge

**Shipped** on `feature/mcp-services`, all from operator reports rather than from the plan: the
About list accounts for switched-off MCP tools, the settings dialog gets a Retrieval tab and a
button that makes it work, retrieval steps read blue in the transcript, and a person can rate
what the application looked like. Workplan task 65 added. 777 tests green, +19 since the
retrieval entry below.

**What the reports found.** Three of these were defects in what had just shipped, and each one
was invisible from inside the code.

- **The MCP tools appeared nowhere in About.** The two sources the catalogue had cannot see
  them: reflection finds `[GlassCoderTool]` methods and an adapted tool is not one; the registry
  holds what was registered, and being off is what keeps them out. On a default install every
  MCP tool is off, which is exactly when someone opens that window. `RetrievalOptions` is now a
  third source.
- **Switching a server on did nothing, and the reason was right there in dim grey.** About said
  "configured, but no recorded tool list" - correct, and useless, because acting on it meant six
  steps through Record mode and back. The tab now has a button that records the lists in one
  press. The diagnosis was never wrong; the affordance was missing.
- **A `CheckBox` whose `Content` is a string eats underscores as access keys.** The Git tab had
  been offering "Advertise gitstatus, gitcommit, gitsync, gitpush" since task 40. Every unit
  test passed through both the broken and the fixed version; only rendering the window showed
  it.

**Decided**

- **The settings dialog gets Retrieval after all, and the earlier argument against it was
  wrong.** It said an arm is a configuration file and a saved preference would ride along - but
  `Git` and `Sandbox` have had tabs for tasks, and `Git:Enabled` is the same kind of switch. The
  layering claim was also half backwards: a `--config` arm wins *over* saved settings. What is
  genuinely at risk is an arm that says nothing about a lever, and **the fix belongs in the arms
  rather than in a UI that hides one**: `Baseline` now pins Critique, Orchestration, bash, both
  retrieval servers and `Mode=Replay` explicitly, every other arm moves one key from it, and the
  "exactly one lever" test measures the difference from baseline instead of counting keys.
- **The tab is minimal on purpose.** Switches, mode, corpus folder, budgets. The per-server tool
  allow-lists stay in configuration: which two of a server's tools to register, and what to tell
  the model they are for, is arm-shaped rather than preference-shaped.
- **Retrieval steps read blue, and blue is not a severity.** Reaching outside this machine is a
  fact about a step, not a complaint about it, so the severity filter is untouched and error
  still wins where both apply. Marked from the configured names rather than a `learn_*` prefix,
  and read from configuration rather than the registry so a replayed transcript is still right.
- **The screen gets an oracle, and it is a person** (task 65). Compile is judged by Roslyn, tests
  by their exit code, the diff by critics; what was on screen was judged by nobody, which is how
  `ea9a1f66` shipped a clipped result field past every green light. Closing a launched
  application now asks for 0-5 and an optional comment, recorded as a `Role: "human"` step named
  `operator_rating` - a step rather than a new record type, so it reaches the JSONL transcript
  and the live view with no new reader and replays with the run it judged.
- **A rating is asked on close and can be skipped.** A modal box over whatever the operator
  turned to next gets answered to make it go away, and a rating given to dismiss something is
  worse than none.

**Validated** by run `122e11c6`: 26 steps, 211k tokens, 1.00 validity, refuted 3/3 at step 20,
recovered in four steps, accepted 1/3 at step 25 and 3/3 by the post-run review - **and rated
5/5, "great result", by the operator**. The first run in this project's history whose screen was
judged by anyone. That is now three consecutive clean runs of the desktop goal at 211k / 234k /
135k tokens.

**Open**

- **The manual step index starts at zero.** The rating landed as `StepIndex: 0` beside the
  worker's own step 0. It appears last in the transcript because rows arrive in order, but the
  `#` column reads 0. The manual Commit and Push buttons have always done this; the rating makes
  it visible. Seed the counter from the highest step seen, or number human steps separately.
- Run `122e11c6` spent steps 9-12 on the XAML-before-handler class again, then two `edit_file`
  refusals reporting *"None of its lines appear in the file"* - the model quoting text that is
  not there - before escaping with `create_file`. Two wasted steps, self-recovered, one
  occurrence. Watch rather than fix.

---

## 2026-08-08 (mcp) — Retrieval, built and switched off

**Shipped** on `feature/mcp-services`: workplan tasks 54-59 and 62-63, reversing task 53's
"not yet". Microsoft Learn and GitHub reach the agent as tools behind one switch each, an
admission policy, and a corpus that answers the tool list as well as every call. 758 tests
green, +34. `Retrieval:Enabled` ships false, so all of it is dormant.

**Why the reversal.** Task 53 declined on two grounds. The structural one - hermeticity is not
negotiable and record/replay is most of the work - stands, and is honoured by building the
corpus before the client. The measured one was schema rent, and it does not survive this
hardware: the worker's token prices are both zero and the Spark serves `--max-model-len
131072`, against which the whole tool block is 2.7% of the window. The priority argument was
also spent - the harness fixes those reviews deferred to had shipped, and run `17f5fa36`
finished the desktop goal in 20 steps and 135k tokens, the cheapest of its nine.

**Decided**

- **Off means absent from the schema, not present and refusing.** A tool the model can see is a
  tool it can pick, so a switch that only blocked execution would measure nothing - and
  `learn-tools-only` would be indistinguishable from `with-learn`.
- **The tool list is an exchange, so it is recorded like one.** That is what lets a Replay run
  register from the corpus and open no socket at startup either, not only during a call.
  Without it the mode that promises hermeticity would have connected before step zero.
- **The name and description are ours, the schema is the server's.** Measured why: Learn
  advertises three tools at 900 characters of schema and 2,675 of description, prose written to
  sell them to a general agent. Locally authored, its two tools cost 917 on the wire. GitHub is
  the reverse - 23,852 of schema across 27 tools - and a schema cannot be rewritten, so only
  subsetting helps. Exactly one of its tools is configured.
- **`McpClientTool` is an `AIFunction` and is deliberately not used as one.** It would drop
  straight into the registry and reach the server directly, which is the path the policy and the
  corpus exist to stand in.
- **The budget asserts four profiles, not one union.** The old single ceiling measured git-on,
  which the operator's settings switch off, so it guarded a configuration nobody ran while the
  one everybody runs had 2,438 characters of unwatched slack.
- **The client's indentation is measured rather than fixed** - 25.7% of every request, and not
  reachable without hand-writing the tool payload, which would put the schema back under our
  control in the way §7 forbids.
- **Admission keys on whether this workspace declares the name.** `CS0246` on a package type is
  a question documentation answers; `CS0103` on a class the model wrote four steps ago is one it
  makes worse. Fed from `DiagnosticSummarizer`, the single point every diagnostic already passes.
- **GitHub text is framed as untrusted where it enters the window**, and carries a `Trusted`
  flag into the transcript. The structural defence is unchanged and is the real one: nothing a
  search returned can satisfy the ladder.
- **No Retrieval tab in the settings dialog, on purpose.** An arm is a configuration file; the
  dialog writes user settings, which sit above `appsettings.json` and below `--config`. A saved
  preference would ride along with every arm that did not override it.

**Open**

- **Nothing has been shown to help, only shown to work.** All eight fixtures are self-contained,
  so a perfect retrieval tool scores exactly zero on them. Task 60 - a fixture whose answer is
  outside the repository - and task 61's arms are both unbuilt, and the second depends on the
  first. Two candidates are down: `System.Threading.Channels` used correctly, and
  `IAsyncEnumerable` consumed with cancellation. Pick by running the goal with retrieval off and
  seeing which the worker actually gets wrong; a fixture it passes unaided measures nothing.
- The gate that replaces the character ceiling is `toolCallValidityRate` at 0.90, and it lands
  with the arms. On free hardware it is the only cost left worth gating on.

---

## 2026-08-08 (last) — The tool list moves to where it can say what a tool is for

**Shipped.** Workplan task 64, done ahead of the retrieval branch because that branch adds tool
sets behind switches and this is the surface that has to say which ones a session registered.
`ToolCatalog` in `GlassCoder.Tools` lists every tool the build knows about — nineteen, thirteen
active on a default install — and About renders them with their purpose, dimming the six the
configuration switched off and naming the setting that brings each back. The status bar opens at
"Ready." and says nothing about tools. 710 tests green, +11.

Also written this session: workplan tasks 54-63, the gated MCP retrieval track, which reopens
task 53.

**Decided**

- **The registry cannot answer "what could this do".** A disabled tool set is never registered
  *and never constructed* — with `Git:Enabled` false, `AddGitTools` is not called, `GitTool` is
  not in the container, and there is no `AIFunction` to read a description from. That is the
  right design and it stays: gating registration rather than execution is what keeps a
  switched-off tool out of the model's schema entirely. So the catalogue reflects over **types**,
  not instances — no construction, no dependencies, keyed on the same `[GlassCoderTool]`
  attribute `ToolFunctionFactory` uses, so a tool added later cannot go missing from it.
- **One description, two routes to it.** The live `AIFunction.Description` when the tool is
  registered — literally what was sent — and the `[Description]` attribute when it is not, which
  is the string that would be sent. A test asserts they agree wherever both exist, so the two
  paths cannot drift; and there is no third set of prose written for humans, which would have
  been a third place to keep correct and the first to go stale. It makes About a review surface
  for the prompt as a side effect: a description that reads badly to a person reads badly to the
  model too.
- **An inactive row names its switch**, built from `GitOptions.SectionName` and
  `SandboxOptions.SectionName` with `nameof` — the same constants the registration reads, so the
  setting a row names and the setting that gates it cannot disagree. "Inactive" alone invites
  "how do I turn it on", which is the reasoning the operator guide's *defaults that refuse*
  already follows.
- **A tool no path registers is a defect, not a switch-off**, and it fails a test rather than
  waiting to be noticed in a window. `ModelContextProtocol` sat pinned and referenced by nothing
  for the life of the project; that shape of dormancy is worth a build break.
- **Active MCP tools will need no change here.** The sweep ends by adding any registered function
  no attributed method declares, which is exactly what a server-adapted tool is, so `learn_search`
  joins the list the day task 57 registers it. Only an *inactive* retrieval tool needs a second
  source, and `RetrievalOptions` does not exist yet.

**Open**

- The schema size on each active row is the generated figure, not what reaches the wire — the
  client re-serialises indented and it arrives about a third larger. Said plainly in the code
  because the number invites comparison with `PromptBudgetTests`, which measures at the socket.
  Task 58 is where the two are reconciled.

---

## 2026-08-08 (late) — The screen is the one oracle the harness does not have

**Shipped.** From runs `ea9a1f66` and `216360bf` and the ui-layout external review, critically
merged: a failing test that keeps failing across edits earns a nudge no applied change can
reset, refutation messages steer UI recoveries away from XAML-parsing tests, run_tests names
its failing tests, XAML writes warn about clip-risk windows and test-project markup,
shell-shaped tool names get the no-shell answer, claims are told to carry build and test
results, the second-refutation caveat lands in advisory mode too, and the limit banner turns
light red. 683 tests green in Tools+Core (+8).

**What the runs said.** `216360bf` was refuted over UI evidence and spent ~28 steps and one
operator token-extension writing XAML-parsing layout tests that can never pass in a plain
test process, copying the app's markup into the test project, then deleting the lot - while
"N of M tests failed" never named which test kept refusing its fixes, and every honest edit
between identical failures reset every counter the sentry had. `ea9a1f66`'s operator defect
(result field clipped by a fixed Height=300 window) survived a green build, green tests and a
MinWidth fix that answered the wrong diagnosis. Meanwhile `e212c61c` - the goal's first clean
run - was accepted by the first panel for one visible reason: it ran build and run_tests
before claiming.

**Decided**

- **The test-outcome streak survives applied changes, on purpose.** Every other counter
  honestly resets when the workspace moves; these two runs edited between every identical
  failure while fixing nothing. Only a different outcome for the same target - green, or a
  different failure - ends the streak. Nudge at three, no stop: ea9a1f66 converged on cycle
  five, and a stop would have stolen its finish.
- **The external review's L1 gate was refused a third time, its own §3 the grounds:** critics
  demand runtime proof "the worker cannot produce", so blocking completion on their approval
  converts good deliverables into stopped runs. The fair half - the record disagreeing with
  its own review - ships instead: the completed-despite-second-refutation caveat now lands
  regardless of CritiqueGates.
- **Rendering advice is notices, never refusals.** The clip-risk and test-project-markup
  warnings ride write summaries; a harness too sure of a rendering judgement is how the gate
  deadlocks of 5c071f37 and a408b61b began.
- **Shell-shaped names get the truth.** `run` meant `rm -rf` in one run and `copy` in
  another; "did you mean run_tests?" answered neither. The reply now names the real paths -
  and that the application is launched by the operator, never the agent.

**Validated** by run `17f5fa36` (same day, goal upgraded with "fully visible;
Height=Auto/SizeToContent or ≥450"): 20 steps and 135k tokens - the cheapest run of the goal's
nine - with build and run_tests called before the claim, a post-refutation recovery of three
XAML-editing steps and zero proxy tests (the same refutation shape cost 216360bf twenty-eight),
the advisory caveat in the run record, and the clip-risk notice correctly silent on compliant
markup. The cost curve across the nine runs: 501k → 519k → 162k → 289k → 504k → 139k → 289k →
641k → 135k.

**Open**

- **The critics misread a disjunctive goal.** The run's first version used SizeToContent
  (compliant); the recovery switched to fixed Height=450 (also compliant, per the goal's own
  "or ≥450"); both were refuted 3/3, the second refutation claiming fixed 450 "contradicts" a
  goal that explicitly allows it - critic pressure moved the model from the better branch to
  the worse-but-legal one. Once is an observation: if it recurs, one critic-prompt line - "a
  goal offering alternatives is satisfied by any one of them" - is the candidate fix.
- Whether "cite build and test results" converts first-panel acceptance stays unanswered:
  this goal's own "fully visible" wording handed the critics a visibility requirement no
  static evidence satisfies, so refutation was overdetermined.

---

## 2026-08-08 (shell) — One more allotment, and a transcript that follows the run

**Shipped.** Two operator conveniences: a tripped step or token ceiling can be extended by one
more allotment of its configured size from a banner, and the transcript follows the live run -
newest step selected, detail pane at its end - until a click on an earlier row pins it.
690 tests green, +2.

**Decided**

- **The loop pauses on the limit question instead of dying on it.** `ILimitExtensionGate` is
  consulted when StepLimit or TokenLimit trips (only those two - time and cost stay where
  configuration put them); approval extends the ceiling by the configured amount and the
  question returns at the next trip. The console registers no gate and stops exactly as
  before; the WPF shell answers with a banner, and cancelling the run answers "stop" so
  Cancel keeps working while the banner is up. A gate that throws is a "no", never a crash.
- **The extension is per-run.** Nothing writes back to settings: raising the configured limit
  for every future run is what the settings dialog is for.
- **The newest transcript row doubles as the "follow live" control.** Selecting it resumes
  following; selecting any other row pins the view (detail from the top) - a transcript that
  yanks the selection away mid-read is unreadable during exactly the runs worth reading. The
  scroll mechanics live in the view code-behind; the view model keeps owning rows and
  selection.

**Open**

- The banner waits indefinitely; a wall-clock limit still fires while it waits, which is the
  honest backstop for a question nobody answers overnight.

---

## 2026-08-08 (night) — The pager that ignored the page number

**Shipped.** From run `c5eb67f6` (41 steps, 504k, TokenLimit - the first regression to the
death pattern since the gate fixes) and a third external review: arguments are validated
against the schema before they bind, reads of one unchanged file count as one loop however
the window wobbles, the TFM repair accepts directory spellings, and a truncated read names
its own continuation. 687 tests green, +6.

**What the run said.** A correctly refused edit pointed at line 81; the model paged toward it
with `read_file(offset: 70)` - another harness's name for `startLine` - and the binder
silently dropped the unknown key, returning the head of the file, marked Succeeded, thirteen
times. Every wobble of the window minted a fresh fingerprint, so the stall sentry never
armed. Fourteen steps and roughly 180k tokens later the model overwrote the file whole and
finished the goal, but the critique recovery - which this time wrote a real integration test
rather than f4ed50e0's packages - died at the token limit mid-fix. Secondary: the TFM widen
never fired because the model spelled the referencing project as its directory, and reading
a framework out of a directory yields nothing.

**Decided**

- **Arguments get the tool-name treatment, one level down.** The registry validates every
  argument name against the function's schema before binding: a proven alias
  (`read_file.offset` → `startLine`) is rewritten and invoked; any other unknown name fails
  as InvalidArguments naming the real parameter list - one corrective step instead of
  thirteen silent no-ops. Integer parameters accept the shapes models send ("70", 70.0);
  fractions are refused with the reason. The binder silently dropping unknown keys was the
  todo_write defect at the argument level, and the fix is the same contract.
- **Reads of one unchanged path are one loop, whatever the window.** A same-path counter runs
  beside the fingerprint tracker: a nudge at four reads with nothing applied between - naming
  startLine, outline, and whole-file overwrite as the exits - and past four they stop
  counting as novelty, so the ordinary stall stop takes over. Only read_file feeds it:
  a directory re-queried with new patterns is exploration, not a loop.
- **The TFM repair resolves directories to their single project file on both sides** - the
  CLI accepts the spelling, so the repair must.
- **A truncated read says how to continue** (`Continue with startLine: N`, outline for C#) -
  the sentence that would have broken the loop at its second step.

**Open**

- The critique-recovery arc remains unmeasured end to end: c5eb67f6's recovery was finally
  substantive (a real test, an app edit to match) but the budget was already spent. The next
  clean run is the first real test of the two-panel critique.
- Argument aliases hold one entry, by the log-proven rule; `limit` (offset's sibling in the
  same foreign idiom) now fails fast with the parameter list, which is the acceptable path
  until a log shows it recurring.

---

## 2026-08-08 (evening) — Efficiency: the run that completed and still wasted a third

**Shipped.** From run `f4ed50e0` (30 steps, 289k, Completed, 6 tests - the live trial of the
morning batches) and a second external review (GrokReview20260808114442.md): known wrong tool
names are rewritten and invoked, `dotnet_project` forgives stray whitespace, the completion
critique judges the recovery too, critics stop refuting over word choice, and todos are asked
for at phase boundaries only. 683 tests green, +10.

**What the run said.** Every prior fix held - the TFM seam repaired itself in one call, the
ladder logged "unverified" over the testless tree, two identical soft failures were counted -
and the run still spent a third of its steps on new friction: `todo_write` twice (the "did
you mean" hint converted the first miss, not the second), a leading-space package id refused
twice by the SDK, and a ten-step critique recovery that added Moq and FlaUI to the test
project without writing a single test that used them, then completed on the spent critique.

**Decided**

- **Aliases rewrite; hints suggest.** A name whose intent is unambiguous (`todo_write` with
  byte-identical `update_todos` arguments) is invoked as what it meant, logged, and recorded
  under the canonical name so failure and repeat keys align. Only log-proven names enter the
  map - an alias is a bet that the model's habit is stable.
- **The critique panel speaks at most twice.** Once on the claim, once on the recovery - run
  f4ed50e0's package theater completed unexamined on the spent critique. The ceiling is hard:
  a second refutation completes the run rather than starting a third argument, with a caveat
  in the record when the critique gates, and without one in advisory mode - advisory invited
  finish-as-is, so finishing as-is is not a caveat. Bounded at two, 4b582162's revert loop
  stays impossible.
- **The refutation message names the failure mode it breeds:** packages without tests that
  use them address nothing. Recovery instructions are concrete because f4ed50e0's was not.
- **Critics judge behaviour, not word choice.** "Dialog" versus "window" refuted two runs of
  the same goal whose built UI covered the ask, two-for-two.
- **Todos at phase boundaries** (system prompt, both the code default and the operator's
  settings copy): 7 of f4ed50e0's 30 steps were plan bookkeeping.
- **Git tools off in the operator's settings for the measurement phase** - five schemas
  re-sent every step of runs that never call them. Revert: `Git.Enabled: true` in
  `%APPDATA%\GlassCoder\settings.json` (backup beside it).

**Open**

- The two-panel critique is untested live: watch whether the second panel converts recoveries
  or merely stamps caveats.
- The alias map has one entry family; other habitual wrong names should earn their place from
  logs, not speculation.
- Auto-`add_to_solution` was proposed again and rejected again - an off-root solution is
  invisible to build-target resolution regardless of membership. If runs keep creating
  ceremonial solutions despite the new warnings, steer `new_solution` away instead.

---

## 2026-08-08 (later) — The seams between the organs

**Shipped.** From an external review (GrokReview20260808.md) of run `ca727be3`, critically
re-reviewed against the two failed predecessors: soft failures now reach the progress
machinery, the wpf↔xunit framework seam repairs itself, zero-test climbs stop reading green,
solutions that govern nothing say so, and the completion critics are bounded to evidence the
worker can produce. 676 tests green, +12.

**What the re-review changed.** The external review's two best findings survived
verification (soft-fail invisibility at `RunProgressSentry`, the never-re-critiqued second
completion); two of its recommendations were refused: re-arming the completion critique would
reinstate the revert-loop its one-shot design exists to prevent, and a refusing XAML
handler pre-check is the gate-deadlock pattern that cost runs 5c071f37 and a408b61b. The
critic fix went the other way - constrain refutation to obtainable evidence - and the XAML
check was dropped.

**Decided**

- **`OutcomeOk` rides the wire only when false.** The AI function layer serialises every
  observation to JSON before the registry sees it again, so a `[JsonIgnore]` flag exists only
  in unit tests - discovered when the sentry test stalled instead of stopping. Successful
  observations stay byte-identical; a soft failure adds one field. The digest now reads
  outcomes off the wire shape too, which it never did live.
- **The tool repairs the mismatch its own templates manufacture.** wpf scaffolds
  net10.0-windows, xunit scaffolds net10.0; on the CLI's "incompatible targeted frameworks",
  the single-TFM base-plus-suffix shape widens the *referencing* project through the change
  log and retries once - the `NormalizeSolutionAdd` contract. Every other shape gets both
  frameworks and the side to change; the CLI's message, which reads as "change the app",
  never reaches the model raw. Scaffold summaries now name the framework so the mismatch is
  visible before the failure.
- **Zero tests is `Unverified`, not passed and not skipped.** A new state, because failed
  would gate a testless tree and skipped would drop the "nothing was verified" line from the
  summary the critics judge. Runs a408b61b and ca727be3 each logged "UnitTests passed" eleven
  times with no test files on disk.
- **Critics are told the worker's evidence universe** - builds, tests, file reads, static
  checks; no app launch, no UI, no screen - and that absent runtime proof is never by itself
  grounds to refute. Runs 008007e1 (3/3, then a fatal re-scaffold spiral) and ca727be3 (2/3)
  were both refuted over evidence no tool can produce; live UI proof is the operator's
  Run-app button by design.
- **`list_projects` and `new_solution` now say when a solution is empty or off-root.** Run
  ca727be3's `src/MultiplyApp/solution.slnx` was both, and no surface ever mentioned it
  again. Auto-adding projects to solutions was considered and rejected: it polishes a file
  build-target resolution cannot see.

**Open**

- The completion critique still runs exactly once; a model that finishes over a refutation it
  answered with new evidence is accepted without a second panel. Watch whether the evidence
  constraint alone is enough.
- Whether "does it compile" should have one authority (a cached design-time build in the
  gate) or the gate should be advisory-only everywhere - the standing question behind
  5c071f37, e8f9186a, 008007e1 and a408b61b - remains undecided.
- `GrokReview20260808.md` items deferred, not refused: compound scaffold op (only if ceremony
  stays expensive live), docs refresh of `docs/grok/tool-evaluation-ai-codegen.md`.

---

## 2026-08-08 — The gate stops manufacturing its own refusals

**Shipped.** From run `a408b61b` (42 steps, 519k, TokenLimit, an app with zero tests): the
pre-write gate now synthesises the csproj's `<Using>` items, concedes on the strike limit
instead of after it, and SymbolHints answers from referenced assemblies. 664 tests green, +7.
Validated the same morning by run `ca727be3`: 21 steps, 162k, **Completed** - the first run
of the desktop goal to finish - with an idiomatic no-`using Xunit;` test file accepted first
try.

**What the run said.** The xunit template declares `<Using Include="Xunit" />` in its
project file; the gate read the csproj for ImplicitUsings and UseWPF but not for Using items
three lines away, and manufactured fifteen CS0246s for a file the real build compiles.
SymbolHints searched only workspace sources, so FactAttribute - sitting in xunit.core.dll,
loaded into the very compilation that reported it missing - drew no hint, and the model
chased the compiler's "assembly reference?" through three no-op package adds and two green
builds. The concession's "after 3 the write will be allowed" asked for a fourth identical
attempt no model makes. Whether a run survived the gate had come down to whether the model
happened to type a using the project already declared.

**Decided**

- **Explicit `<Using>` items are synthesised; SDK-flavour sets still are not.** The project
  declares the items, so the real build compiles against them and so must the gate; Web/Worker
  namespaces live in packages the compile may not reference, and emitting those would
  manufacture the opposite error.
- **The strike limit is the attempt that goes through** (`>=`, not `>`), with the countdown
  reworded to say so. A promise of leniency one attempt past the last refusal converts nobody.
- **SymbolHints asks the failing compilation's own reference set** for names no source
  declares, and names the namespace, assembly and exact using directive in the refusal.

**Open**

- `add_reference` still failed on the wpf/xunit TFM seam (3 steps to recover) - fixed in the
  next entry.
- The ladder counted a testless workspace as a passing UnitTests rung throughout - likewise.

---

## 2026-08-07 (night) — A refuted finish, a scaffold in a file's clothing

**Shipped.** From run `008007e1` (42 steps, 501k, TokenLimit): `dotnet_project new` refuses
file-named paths and paths inside or above an existing project, and every file `dotnet new`
scaffolds is recorded in the change log as created-by-this-run. 657 tests green, +8.

**What the run said.** Steps 0-23 were flawless - app, tests, 5/5 passing. The completion
critique refuted 3/3 (dialog-vs-window wording; no runtime evidence), and the recovery
asked `new` for `src/MultiplyApp/DialogWindow.xaml` - a file name, inside the project being
edited - because no window-item template exists. A complete second application landed nested
in the first; deleting it file-by-file consumed the rest of the budget, and a revert
resurrected a deleted scaffold file because files written by `dotnet new` had no change-log
baseline: "how this run found it" was whatever the first later touch recorded.

**Decided**

- **Refuse the hazardous scaffold while refusing is one cheap step.** `list_projects` had
  warned about nesting after the fact all along; the same knowledge now runs before six files
  exist, and the refusal points at `create_file` - the tool the model actually wanted.
- **Scaffolded files enter the change log as creations** ('' → content), so revert means
  what it says: the file goes. The template-stub deletion now records creation *and* removal.

**Open**

- `file_operation` still has no recursive delete; undoing a bad scaffold remains file-by-file
  (mitigated by refusing the scaffold instead).
- The critique demanded evidence no tool can produce - addressed on 2026-08-08.

---

## 2026-08-07 — Clean stops losing to a single held handle

**Shipped.** From the operator's report that Clean left subfolders standing: the pane's clean
now empties the writable roots leaf-first, and its summary survives the refresh that follows.
647 tests green, +2.

**What was found.** Clean always meant to delete subfolders - `Delete(recursive: true)` - but
the framework's recursion abandons a whole subtree at the first file it cannot remove, and in
a Dropbox-synced workspace there usually is one: held for hashing (GlassCoderTest's `bin`/`obj`
are never sync-ignored), or copied read-only into build output. One stubborn file kept every
subfolder around it alive. Worse, the refresh after a clean overwrote the status line at once,
so "2 could not be" flashed away unread - partial cleans looked like silent refusals to delete
folders.

**Decided**

- **Bottom-up, per-entry sweep.** Read-only comes off before the delete, three spaced retries
  outlast a sync-client hold, an entry that vanishes mid-attempt counts as removed, and a
  folder is only asked to go when its own sweep left it empty. A file that genuinely will not
  go costs itself and the folders directly above it, nothing beside it; failures name their
  workspace-relative path.
- **The clean summary outlives the refresh.** `RefreshAsync` now says whether the read
  completed, and the clean puts its summary back on success. A failed read keeps its error -
  a pane that cannot see the workspace outranks a tidy summary.

**Open**

- The retries sleep on the UI thread - worst case ~150ms per stubborn entry - so a workspace
  with many held files makes Clean noticeably sluggish before it reports.

---

## 2026-08-06 (coda) — The swap the CLI kept refusing

**Shipped.** From reviewing run `4b562c91` (20 steps, 123k - the template fix verified): a
swapped `add_to_solution` is now put the right way round. 645 tests green, +3.

**What the run said.** The scaffold detour is gone - `new wpf` in one call, straight to `src`,
skeleton edited in place. The new bottleneck was solution ceremony: five `add_to_solution`
calls with the project and solution swapped, every one failing at the CLI with "Solution
argument is misplaced", plus two hallucinated `run` tool calls trying to escape to the raw CLI.
The run shipped an **empty** `sln.slnx` and claimed success over it; nothing downstream noticed
because build targets the csproj.

**Decided**

- **When the argument names a solution, the shapes cannot be what the contract says and the
  intent is unambiguous** - the edit_file lesson again. The project is the path when it names
  one, else the directory's single project; the solution is taken as named when it exists, else
  found beside the project (a bare `sln.slnx` means "the one I just made there"). A shape that
  cannot be repaired goes through unchanged and fails where it always failed.

**Open**

- Five near-identical failures armed no loop-breaker: `dotnet_project` reports a failed command
  as an *ok* observation (information, not fault), so the sentry's failure counter never saw
  them, and the varying arguments kept the stall tracker quiet. Failure-as-information tools
  are invisible to the repetition machinery - the class remains even though this instance is
  fixed.
- The critics' verdict on "compiles but untested" straddles the majority line: the same claim
  shape was refuted 2/3 in run `e3993510` and accepted 2/3 in `4b562c91`, with the same
  dissenting rationale at 0.9 both times.

---

## 2026-08-06 (last) — The template the model kept asking for

**Shipped.** From reviewing run `e3993510` (the first healthy WPF run): `dotnet_project` now
offers `wpf` and `winforms`, and the schema says so. 642 tests green, +2.

**What the run said.** The morning's fixes verified live - MainWindow.xaml.cs landed first try
via the missing-partial inconclusive path, the critics refuted a premature "done" and got a
tested Calculator extraction out of it, and every gate refusal was true signal. The remaining
waste was the scaffold detour: the model asked for 'wpf' unprompted in both WPF runs, was
refused both times, and spent ~7 steps (~20% of the run) converting a console project by hand -
during which the template's Program.cs failed three ladder climbs before being deleted.

**Decided**

- **`wpf` and `winforms` join the template list**, and the argument description names them -
  the schema is the one place the model reliably reads before its first call. The desktop
  scaffold is a starting skeleton, never a stub: unlike Class1.cs it is kept, and the summary
  says to edit it in place. Using the SDK's template also pins the SDK's own TargetFramework,
  ending the model's silent net8 habit.
- **The path description now says "in a writable root (not '.')"** - the other per-run tax,
  paid once in the schema instead of once per run in a refused call.
- **The schema budget was honoured, not raised.** The additions were paid for by cutting
  rationale from the same tool's descriptions ("with the dotnet CLI rather than hand-editing"
  became "never hand-edit"), per the budget test's own standing instruction.

---

## 2026-08-06 (night, later) — The pane learns to press F5

**Shipped.** A Run app button under the workspace tree: launches the workspace's application on
the desktop via `dotnet run`, detached, live and interactive. 640 tests green, +5.

**Decided**

- **On the host, never the sandbox — that is the point, not a compromise.** The verification
  ladder proves the tree compiles and its tests pass; whether the window opens and its dialogues
  behave is only answerable where windows exist. The process is the operator's from the moment
  it starts: its own console for build output, its windows on the real desktop, closed by the
  human, launched through the `IDesktopShell` seam like every other `Process.Start`.
- **An application is a csproj that says `OutputType` Exe or WinExe**, read directly like every
  other project-file question the harness asks — no MSBuild. Libraries and test projects are
  simply not applications; copies under `bin` (publish output) are excluded via the deny globs,
  because running a copy runs yesterday's app. Several applications → the first alphabetically
  runs and the status names how many others exist.
- **The Dropbox sweep runs before the launch.** A host `dotnet run` creates bin/obj outside the
  sandbox seam that normally pre-marks them — the exact gap the GlassCoderTest lock flakes came
  from — so `EnsureWorkspaceMarked` fires first and the first build cannot race the sync client.
- Disabled mid-run, like Clean and the git buttons: a host build racing the agent's own builds
  over the same obj helps neither.

---

## 2026-08-06 (night) — Two conveniences for test runs

**Shipped.** The goal box remembers the last run's prompt across a restart, and the workspace
pane grew a Clean button that empties the writable roots. 635 tests green, +7.

**Decided**

- **The last goal lives in the registry (`HKCU\Software\GlassCoder`), not the settings store** -
  deliberately. Everything the settings store saves feeds `IConfiguration`, and the provenance
  stamp hashes that configuration to identify a run's arm (`ProvenanceStamp.ConfigHash`); a
  prompt saved there would relabel every arm on every new prompt. UI state lives where
  configuration never looks, behind `IUiStateStore` so tests never touch the real registry.
  Saved at the moment Run is pressed - not per keystroke, and before the run, so a crash still
  leaves the pre-fill.
- **Clean empties exactly the writable roots, nothing else.** A run's output lives inside the
  folders the guard lets it write; a README beside them or the workspace's own .git is not a
  run's to have made, so not Clean's to delete. Roots are recreated when missing, a root that
  is not strictly inside the workspace (".", an absolute path) is skipped, and locked files are
  reported and skipped rather than aborting the sweep - Dropbox holding one handle should not
  win the whole clean. Asks first through the shell seam (`IDesktopShell.Confirm`), where
  closing the dialog means no; disabled mid-run, like the git buttons and for the twin reason.

**Open**

- Clean bypasses the change log, so `BuildCache` could in principle replay a cached green build
  over the emptied tree. In practice a fresh run scaffolds first and scaffolding empties the
  cache; noted in case a run ever builds before it scaffolds.

---

## 2026-08-06 (evening) — What the digest keeps, and what the sentry hears

**Shipped.** The two remaining layers of the anti-loop design: the compaction digest now keeps
outcomes, and the failure sentry now hears repetition through interleaved work. 628 tests green,
+5 net.

**What prompted it.** Two findings from re-reading run 5c071f37 against the morning's fix. First:
`DigestCompactor` read only the calls, never the results - so at the compaction horizon every ok
flag and every refusal reason vanished, ten refused writes compacted into what read as ten
successful ones, and "Do not repeat a call above" told the model not to retry a write that never
landed. Second: `RunProgressSentry`'s failure counter reset on any interleaved success and keyed
on the full error text - the run checked a build between every refusal (rational, not noise), so
ten identical refusals never counted three consecutive - and the morning's strike countdown,
embedded in the error message, made every repeat look novel to a detector keyed on that message.

**Decided**

- **The digest states outcomes, not just calls.** Each folded call is marked ✓/✗ via a new
  non-generic `IToolObservation` view; a failure carries its error code and the first line of its
  reason. "Do not repeat" now scopes to calls that did not fail, and a second line states the
  inverse: calls marked ✗ changed nothing.
- **Identical rows aggregate: ✗ create_file(…) (×10).** The count is the synthesis - it says
  "this exact attempt keeps happening" without asking the model to notice it across a list.
  Aggregation keys on the stable first line, so varying detail lines (a strike countdown, a
  diagnostics total) do not defeat it.
- **Failure identity is the first line of the error, per signature, until a change is applied.**
  Prose that synthesis writes must never be prose that detection keys on. The sentry's counts
  now accumulate across interleaved reads and green builds; only an applied change - the one
  event that honestly resets the argument - clears them. `MaxIdenticalToolFailures` changes
  meaning accordingly: "same failure N times with no change applied in between", not
  "N times consecutively". A read-only success between failures no longer launders the count.

**Open**

- The nudge latches never re-arm after compaction folds a nudge away; accepted for now because
  the digest's aggregated ✗ rows carry the same fact across the horizon.
- A fold that cuts between a call and its result leaves that call unmarked in the digest -
  listed, not guessed at.
- Both new mechanisms are deterministic and cheap; whether they change run outcomes is a live
  question for the next batch of runs, same as the concession.

---

## 2026-08-06 (later) — The gate learns WPF, and learns to concede

**Shipped.** From runs `d2b7372e` and `5c071f37` (the WPF multiply task, both dead at TokenLimit):
the pre-write compile now reads XAML-generated partials, stands aside when it cannot, and concedes
an argument it keeps losing the same way. 624 tests green, +13.

**What the runs said.** The markup compiler declares `InitializeComponent` and every `x:Name`
field in `obj/`, which the deny list excludes — so a *correct* WPF code-behind drew CS0103 from
the pre-write gate every time, ten refusals in one run, while `build` kept answering green in
between. The agent tried every reasonable variation, then shipped a window with no handler. Third
instance of the class the analyzer already documents twice (unbuilt references, stale
references): the approximate compile missing compiler-generated context and gating on it.

**Decided**

- **The gate reads the build's leavings rather than re-deriving them.** For a `UseWPF` project the
  compile includes the newest `*.g.cs`/`*.g.i.cs` per page from `obj/` — the one narrow, read-only
  crossing of the obj deny list, because that is where the missing declarations already sit.
- **Missing or stale generated markup makes the whole compile inconclusive**, exactly like an
  unbuilt reference: a page never built, or a `.xaml` newer than its partial, and the answer would
  be about the reference set, not the code. A resource dictionary (no `x:Class`) demands nothing.
- **After N identical refusals of one file, the gate stands aside** (`MaxIdenticalRefusals`,
  default 3): the write lands with a warning and the build adjudicates. The WPF blind spot is
  fixed where it lived, but the next blind spot will present identically, and its cost should be
  capped at N steps, not at the token budget. The countdown is said in the refusal itself, so the
  model can choose to run the build instead of trying an eleventh variation.
- **One tracker for create_file and edit_file together, keyed per run and per file** — the failed
  run alternated the two verbs against the same code-behind, and a per-tool count would never
  trip. A different error set restarts the count (the model exploring is information, not a loop);
  a landed write wipes the slate; rung 1 syntax refusals are never conceded, because a file that
  cannot parse has no blind-spot excuse.

**Open**

- The concession warning tells the model to run `build` next; nothing yet *makes* the next build
  report land with priority if it disagrees with the conceded write. Watch a live run.
- `Directory.Build.props` inheritance is invisible to both `UseWPF` and `ImplicitUsings`
  detection, in the same deliberately-conservative way.

---

## 2026-08-06 — The day the observations learned to tell the truth

**Shipped.** Seven commits (`5db383e`…`b7aa360`) from analyzing four live runs, each run exposing
what the previous fixes could not yet see. 583 tests green, +35 today.

**What the runs said, in order.**

- `d18c0e57`/`48a7af6a` (morning, 29+25 steps for one small task): half the steps were spent being
  misled - "Build failed with 0 error(s)" answered with blind identical retries, "0 of 0 tests
  failed" read as green, a `.sln` glob for a file .NET 10 had written as `.slnx`, and six
  discovery steps over a five-file workspace. The first run "Completed" over eleven red builds.
- `d21eb210`: hit CS0101 (its class colliding with the classlib template's namespace), received it
  as "1 error(s) across 0 file(s)", guessed wrong, **deleted the only copy of its deliverable**,
  went green over the empty template, and reported success on a file that never existed.
- `21f25fea`: refused one scaffold at the unwritable root, then cycled three read-only calls for
  25 steps of byte-identical answers - 100% tool-call validity all the way to the step limit.
- `d9c984cf` (headless, via `glasscoder run`): 12 steps, complete, both stubs handled - the
  first run of the day where every mechanism fired and nothing needed explaining.

**Decided**

- **The information has to be in the message the model is already reading** - the day's one
  principle, applied eight ways: raw output tail when the parser types nothing, zero-tests said
  loudly in both directions, the real solution path from `dotnet_project`, orphan files announced
  at `create_file`, ambiguous edits naming their line numbers, unknown tools suggesting their
  nearest real name, writable roots in the opening window, and the workspace map speaking even -
  especially - when the workspace is empty.
- **A suggestion the model reliably ignores is not a mechanism.** The test stub was named-not-
  deleted first ("replace it or delete it"); two runs read the warning and left it padding the
  pass count. Both template stubs now die at scaffold time, through the change log.
- **The located-diagnostic regex must survive parentheses in paths.** `[^(]` stopped at the "(" in
  `Dropbox (Personal)` - on this machine no compiler diagnostic had *ever* carried its file and
  line. This was the hidden half of "0 error(s)", and the reason `d21eb210` could invent a wrong
  theory unchallenged.
- **Progress-watching is one component, not ten flags.** `RunProgressSentry` owns the failure
  loop-breaker, the stall tracker, and the completion gate. The stall unit is deliberately the
  *step*, consecutive, not the call cumulative: a habitual status check beside novel work, or a
  re-read after compaction dropped the content, must never read as a stall. Its stops
  (`Stalled`, `RepeatedToolFailure`) are limit exit codes, not internal errors.
- **The harness excludes its own build output from Dropbox.** The launcher sweeps the launched
  folder at launch - wrong root and wrong time for a workspace the harness scaffolds into
  mid-run. `DropboxIgnoreMarker` rides the sandbox seam around every command, pre-creating marked
  bin/obj beside each project file; the transient-lock build flakes get a 1s in-tool retry as the
  symptom-side guard. Dropbox-side sync exclusions were deliberately left alone.
- **Green ≠ goal-met is not the completion gate's problem.** The gate challenges a stop over a
  red tree once, then records an insistent one. Judging whether a *verifying* tree also achieves
  the goal is the critique rung's designed role - enabling it is configuration spend, not code.

**Worth knowing**

- Both stall shapes are invisible to tool-call validity: the failed-loop scores 100% because the
  calls bind, the success-loop because they succeed. The transcript is where dead runs are found.
- Verification messages only ever reached the log, not the model, in three separate places before
  today ("Nothing buildable", stub existence, writable roots). Grep for `LogWarning` near
  model-facing moments when a run behaves as if it wasn't told - it probably wasn't.
- The headless surface (`glasscoder run --goal … --repo …`) is the fastest way to trial a harness
  change: same DI graph as the desktop app, exit codes, no UI in the way.

**Open**

- **This evening's trial** is the end-to-end validation: reset `GlassCoderTest`, rebuild, same
  goals. Watch for: the map's empty-workspace orientation replacing the 30-step spiral; stub
  deletions in the scaffold summaries; compiler diagnostics arriving *with file and line*; the
  sentry's nudge appearing only if the model actually stalls. The midday `tests/UnitTest1.cs`
  leftover predates stub deletion and vanishes with the reset.
- The critique rung stays off, so a green-but-empty completion is still possible - if the evening
  trial shows another goal regression, enabling critics is the next lever, and it costs tokens.
- `MaxStalledSteps = 5` is a first guess. A worker this small may need the nudge earlier or the
  ceiling later; the trial's transcripts will say.

---

## 2026-08-04 — The gate judged the fix against a library that no longer exists

**Shipped.** Three fixes from reading run `e8f9186a`. 538 tests green, +8.

**What the run said.** Goal: *"change the multiplication of the elements from value 10 to a
parameter set in the calling function"* — inherently a two-project change. 21 steps, 205k tokens,
stopped at TimeLimit with the workspace half-migrated. Step 6 changed the library signature,
verified against the library project alone, and passed. Then the model did the right thing eight
times — updated the test project's call sites, in the flat shape, the `edits` list, and finally
all six call sites in one call — and the write-time gate refused six of them with
`CS1501: No overload for 'SortAndMultiply' takes 2 arguments`.

The gate compiles the edited file against DLLs scavenged from the project's own `bin`, and the
test project's copy of `MyMathLib.dll` predated the signature change. That made the refusal a
**deadlock**, not a transient: the gate only believes the DLL, the DLL only refreshes on a
successful build of the test project, and the test project cannot build until the very edit being
refused has landed. No sequence of tool calls escapes. The model even tried — step 18 called
`build "."`, was told to use `list_projects`, never did, and went back to editing.

**Decided**

- **A gate that cannot know must not gate.** The scavenger now records each DLL's write time, and
  a reference older than any source of the project it was built from makes the compile
  *inconclusive* — the same answer an unbuilt reference already got, for the same reason: the
  diagnostics would be about the reference set, not the code. `EditFileTool` already lets
  inconclusive through with a note, so the fix is one new check, not a new pathway. It errs only
  in the safe direction: a wrongly-suspected reference costs one unverified write, never a wrong
  refusal.
- **The ladder builds what a library change can break, not what it cannot.** When one project owns
  the change, `ResolveBuildTarget` now finds the projects that transitively reference it and
  targets the dependent at the top of the chain — building it builds the owner first, so one
  target covers the affected closure. Two unrelated dependents fall back to the root solution;
  without one, the owner. At step 6 this would have said "5 call sites broke" instead of green.
- **`build "."` names the projects in the answer.** Pointing at `list_projects` is a hop the
  model demonstrably does not take. Same lesson as the `edit_file` hint repair: the information
  has to be in the message the model is already reading.

**Worth knowing**

- **This failure class is invisible to tool-call validity.** Every one of the eight failed calls
  parsed and executed; the run scores 1.00. What the metrics cannot see is a *correct* edit
  refused on stale evidence — worth remembering when a run looks clean in the numbers and dead in
  the transcript.
- The refusal's wording asserted the opposite of the truth ("it would break") — the same shape as
  `path_not_allowed`: a confident wrong reason sends the model somewhere it can never recover
  from.
- The staleness comparison leans on MSBuild's copy preserving write times, which is what makes
  "DLL older than the sources of its project" readable straight off the file system.

**Open**

- `GlassCoderTest` is deliberately left half-migrated — two-parameter library, one-parameter test
  calls — as a ready-made retry: the same goal again should now complete in ~10 steps, and is the
  end-to-end validation these fixes still lack.
- The deeper fix — compiling workspace `ProjectReference`s from source so the gate stays
  *authoritative* across projects instead of merely humble — was weighed and deferred until it
  earns its machinery (transitive references, caching).

---

## 2026-08-04 — The clock that lagged the run by one action

**Shipped.** The transcript's elapsed column now reads the run's clock at each step's *end*.
530 tests green — none added; the elapsed suite was re-pinned rather than grown.

**What was wrong.** `Elapsed` was `StartedAt − runStart`: the clock at the moment the step
*began*. But a row only appears once its step completes — the record is written after the tool and
the ladder — so the newest row always understated the run by exactly the action it had just
watched. With the worker at ~13 s a step, the transcript's bottom line was permanently a step in
the past, and the first row of every run read `0:00` after visibly working for a dozen seconds.

**Decided**

- **The anchor is `StartedAt + StepLatencyMs`.** `StepLatencyMs` is the whole step — model call,
  tool, verification ladder — because `AgentLoop` stamps it when it writes the record, which is
  also the moment the row appears. Clock and row now agree about what "now" is.
- **The origin stays the first step's start.** So a run's first row now reads its own duration
  rather than `0:00` — intended, not an off-by-one. Latency beside it still answers "how long did
  this one step take"; elapsed answers "how deep into the run were we when this landed".

**Worth knowing.** The old test helper's 120 ms step latency is invisible at second granularity,
which is why the original suite could not have caught this: pre- and post-action elapsed format
identically when the action costs nothing. The re-pinned first test uses multi-second latencies so
the two behaviors read differently; the other three cases (per-run restart, hour field, backwards
clamp) hold as they were.

---

## 2026-08-04 — The change log does not get to say what exists

**Shipped.** One guard in the workspace pane, three tests. 530 tests green, +2.

**What was seen.** A file the run deleted stayed in the tree — green, semibold, counts and all. It
was not actually *remaining*: it was removed correctly and resurrected seconds later, which is why
it read as odd rather than as broken.

1. `file_operation` deletes the file and marks its change Applied. The pane's `Record` runs first —
   change events post at Normal priority, the watcher's drain at Background — and paints the
   still-present node green.
2. The drain rescans the path, sees it is gone, removes the node. For a moment the tree is right.
3. The ladder finishes its build and `AgentLoop` re-updates every applied change of the step to
   attach the verification summary. `ChangeLog.Update` raises `Changed` on *every* update, "deleted"
   is not a concept `FileChangeSummary` has — a delete is just an Applied change whose after-text is
   empty — and `Apply` called `EnsureNode`, which creates whatever it cannot find. The dead file
   returns, ancestors forced open.

The drain takes milliseconds and the ladder seconds, so step 3 lands after step 2 every time —
deterministic with `VerifyAppliedChanges` on, which is how it runs. The same mechanism resurrected
the old path of every move (its removal change gets the same re-update), and Refresh brought the
whole set back again through `Summarise`.

**Decided**

- **The change log colours the tree; existence is the watcher's to say.** That was already the
  stated design — "two sources answering two different questions" — but `Apply` → `EnsureNode` let
  one source answer the other's question. The fix is one gate: `Apply` returns before marking when
  the file is not on disk. The live path and the Refresh replay both go through it, so the delete
  ghost, the move ghost and the Refresh ghost close together.
- **Creation is unaffected because every tool writes before it records Applied.** Which is also why
  `A_change_to_a_file_the_tree_has_not_seen_creates_it_expanded` had to change: it recorded a change
  for a file that never touched disk — a shortcut no tool takes, and exactly the gap the bug lived
  in.

**Worth knowing**

- The regression tests replay the sequence rather than assert the summary: apply, delete on disk,
  pump until the watcher has dropped the node, then re-raise the change the way `AgentLoop` does.
  Raised on the dispatcher thread, `Record` runs synchronously, so the assertion needs no second
  pump.
- The suite ran in Release because the app was open — watching this bug, fittingly — and holds the
  Debug binaries. The open instance keeps the ghost until it restarts.

**Open** — the rest of the same review, seen from the operator's chair and not addressed here:

- The run latch takes the first `Changed` event of *any* run id after Run is pressed. A human revert
  in the gap before the run's first change latches the wrong run, and the whole run paints nothing.
- Every applied change re-expands the folders above it, so collapsing a folder mid-run is futile.
- A deletion leaves no trace in the run's story — the file just vanishes, with the −N nowhere.
  Whether deletions deserve their own visual (a struck-through row?) is undecided.
- Refresh rebuilds every node: expansion choices, selection and scroll are lost — and a watcher
  buffer overflow triggers that rebuild unprompted, because the deny globs filter events after the
  OS buffer, not before it.

---

## 2026-08-04 — The run that failed on the tool I had just reshaped

**Shipped.** Three fixes to `edit_file`, from reading run `9fad0808`. 528 tests green, +5.

**What the run said.** Same goal as `8a77ee00` four hours earlier, same model, one difference: batch 2
had made `edit_file` take a list of edits and nothing else.

| | `8a77ee00` (12:06) | `9fad0808` (13:26) |
|---|---|---|
| Steps | 19, Completed | 22, **Cancelled** |
| Tokens | 117,319 | 157,355 |
| Tool-call validity | **1.00** | **0.86** |
| Tests written | 5, passing | 0 |

0.86 is the worst of the twelve runs in `metrics.jsonl`; the next worst is 0.96. Steps 0–13 were
good — it scaffolded a classlib, **used `file_operation Move`** to relocate the source into it (the
first real use of that tool), built green, scaffolded xunit, added the reference. Then eight
consecutive steps on `edit_file`, cycling three shapes:

- Steps 14, 17, 20: the flat `{path, oldText, newText}`. Step 14 was the run's *first* `edit_file`
  call, so it was not copying a bad example from context — that is what the model does unprompted.
- Steps 15, 21: `edits` with `path` left at the top level and omitted from each edit. The harness
  answered `path_not_allowed: Path is required.`
- Step 18: the one well-formed call, correctly refused for `CS1513: } expected`.

One correct shape in six attempts, and `UnitTest1.cs` was still the untouched template stub.

**Decided**

- **The flat shape is primary again, with `edits` alongside it.** Six runs at 1.00 validity say
  `edit_file(path, oldText, newText)` is what this model emits; the list stays for the multi-file
  case that motivated task 46. This is the same lesson line-ending tolerance taught: *a shape the
  model does not reliably produce is a contract the harness should not insist on.* I had the
  precedent in hand and went the other way with it.
- **A top-level `path` fills in for edits that omit it.** Not politeness — the information was there
  five times over and the harness refused on a technicality.
- **`path_not_allowed` was the wrong code and that is why the run never recovered.** It sent the
  model to inspect the writable set instead of its own arguments. Malformed calls now answer
  `invalid_argument` with both shapes spelled out in the hint.

**Worth knowing**

- **I optimised the number I could measure.** The batch-2 argument was that a second tool costs ~880
  schema characters, about 150 tokens a request. The reshape cost ~40,000 tokens and a cancelled run
  on one task. `PromptBudgetTests` measures prefill; it cannot see whether the model can drive the
  schema at all, and that is worth more than the characters. Said so in the test, next to the number.
- Declaring both shapes cost 414 characters, paid for by dropping the descriptions duplicated between
  the flat parameters and `FileEdit`'s properties — the same text was on the wire twice — and by
  trimming the six git tools, which nothing had touched yet. **13,687 total, below where batch 2 left
  it.**
- The new tests go through `ToolRegistry.InvokeAsync` with argument bags rather than calling the
  method, because binding is where the run failed and a direct call would prove nothing. One of them
  pins that a double-encoded `edits` string still binds, which the model did three times.

**Confirmed by the re-run** (`6b9118b8`, then `12df72e1`, both Completed at 1.00 validity).

`12df72e1` is "add unittests" — the task that produced the first failure ever analysed here. Step 8
is `edit_file` in the flat shape, parsed, succeeded, first attempt: byte for byte the call that
failed six times the run before.

| Run | Steps | Outcome | Tokens | Validity | Tests |
|---|---|---|---|---|---|
| `bee2e874` | 30 | StepLimit | 257k | 1.00 | 0 |
| `bb0af8f6` | 30 | StepLimit | 220k | 1.00 | 0 |
| `9fad0808` | 22 | Cancelled | 157k | 0.86 | 0 |
| `12df72e1` | **11** | **Completed** | **57k** | 1.00 | **6 passing** |

Six tests, all green, verified against the working tree rather than taken from the transcript.

**The diagnosis needed one correction.** Both runs sent `update_todos` with `items` as a
*double-encoded JSON string* — `{"items": "[{\"id\": ...}]"}` — exactly as they had sent `edits`, and
it bound without complaint, as it always has. So the model can produce array parameters. What it
could not do was stop producing the flat shape it already knew. **The failure was the absence of the
familiar shape, not the presence of the array** — which is a more useful rule than "arrays are hard",
and a narrower one: an array is fine as an *addition*, and dangerous as a *replacement*.

**Worth knowing, second pass**

- Neither run called `build` or `run_tests`. The ladder ran them and reported back, which is what
  `builds: 1, testRuns: 1` in the metrics means against a trace containing neither. The agent's
  closing "All tests pass" was grounded: after step 8 it received *"Automatic verification of your
  change passed (reached UnitTests)… 6 tests passed."* I had it down as a possible hallucination
  before checking the prompt.
- `update_todos` is being used as ceremony. Both runs called it once, at the very end, with a single
  item already marked `Completed`. It is the most expensive schema in the harness at 1,186
  characters and it is writing a receipt.
- Steps 6 and 7 of `12df72e1` are the same `read_file` twice in a row. Ten seconds, and the kind of
  thing that was invisible before argument logging.

**Open**

- **Batch 2 remains entirely unproven.** No run has yet called `find_symbol`, `read_file(outline:)`,
  `run_tests(listOnly:)` or `list_changes`. What these two runs exercised was task 44/45 work —
  `dotnet_project`, `create_file` overwrite, the MSB1003 hint — plus the `edit_file` repair. The
  harness is measurably better than it was before batch 2, and none of that improvement is batch 2's.
- `update_todos` is the next thing to weigh against its cost, on the evidence above.
- `GlassCoderTest` is clean again: `src/MyMathLib` and `tests/MyMathLib.Tests`, six passing tests, no
  stubs left over. The `ArrayUtils` wreckage from the cancelled run is gone.

---

## 2026-08-04 — Batch 2: four capabilities for forty-five tokens, and the whitespace nobody was counting

**Shipped.** Tasks 46, 47, 51 and 52, plus decisions recorded for 48 and 53. 523 tests green, +35.

**The number that matters.** The advertised schemas went from **13,547 to 13,726 characters** — about
45 tokens per request — and bought multi-file edits, file outlines, symbol search, test discovery and
a formatting verb. The previous entry left this with ~450 characters of headroom and an instruction:
*the next tool to be added should trim something, not raise this again.* It was followed.

**Decided**

- **Three of the five arrived as parameters, not tools.** `file_outline` became
  `read_file(outline: true)` (150 chars, not ~450). `list_tests` became `run_tests(listOnly: true)`
  (113, not ~450). `dotnet format` became a `DotnetProjectOperation` (37). Each is the same request
  at a different setting, and a setting is a flag.
- **`apply_patch` did not ship; `edit_file` grew a list instead.** Two tools doing the same thing at
  different arities is exactly the pattern the budget test exists to catch — `edit_file` was 901
  characters and a second tool would have been ~880 more, on every request of every run. Reshaping
  the one tool cost 373. A single edit is a one-element list, and the multi-file path is now the
  default rather than an alternative the model has to notice.
- **The workplan's "one approval for the batch" was rejected on inspection.** `RequestActionAsync`
  is governed by `RequireApprovalForPush`, so routing file writes through it would have put them
  behind the *push* switch — a safety setting silently doing something other than what it says. And
  the prompt shows a diff: a reviewer approving three files should see three diffs. Approval stayed
  per file, which also means refusing one file still lets the rest land.
- **`find_references` is not being built** (task 48), and the reason is the asymmetry with its
  sibling. `find_symbol` reads the syntax tree, so its worst failure is "not found" for something
  that lives in a package. `find_references` needs semantics, and on a reference set scavenged from
  `bin/` its worst failure is **"nothing calls this" when something does** — which an agent acts on
  by deleting live code. The two look alike; their failure modes are not comparable.
- **Package knowledge (task 53) waits for record/replay.** No transcript analysed so far shows a run
  failing on a package version — the failures were line endings, a missing solution, and a tool that
  could not scaffold. Shipping `nuget_info` live "for now" would put a network call in the loop and
  quietly break the Lab's ablations, which is the failure the task was written to avoid.

**Worth knowing**

- **`AIJsonUtilities.DefaultOptions` writes indented, and it was serialising every tool observation
  fed back into the conversation.** Unlike a schema — re-sent once per step — a tool result is
  written *into* the conversation and then carried for the rest of the run, so a grep returning
  forty matches paid for its own whitespace on every subsequent step until compaction. Fixed by
  copying the options with `WriteIndented = false`; `PromptBudgetTests` now measures it.
- **About a fifth of the "schema budget" is whitespace we do not control.** `update_todos` is 567
  characters leaving `AIFunction.JsonSchema` and 1,186 on the wire: the OpenAI client re-serialises
  the schema through the library's own indented options. Worth knowing before someone reads a number
  in that test as prose they can shorten.
- **What got cut to pay for this was rationale, not guidance.** `list_projects` used to tell the
  model it "answers in one step what globbing for *.csproj answers in four". That sentence was for a
  human reading the source, and it was being re-sent on every request of every run. Eleven
  descriptions were trimmed the same way; `build` lost a third of its size and none of its meaning.
- The Lab's Phase 1 checkpoint drives `edit_file` through the registry with scripted JSON, so its
  fixtures now carry the nested `edits` array. That it passes is the end-to-end evidence that the
  new wire shape deserialises — worth more than a unit test of the same thing.

**Open**

- `find_symbol` is the one new tool name (531 chars) and it has not yet been called by a real run.
  `file_operation` and `list_changes` from the previous batch are still in the same position. If a
  run finishes without touching any of them, that is worth reading as evidence.
- `dotnet_project Format` snapshots up to 500 sources to work out what the SDK rewrote, because the
  SDK will not say. Fine for a project, wasteful for a solution.
- The tutorial docs describe an eight-tool harness; there are now thirteen without git.

---

## 2026-08-04 — The workspace pane stops reporting the change log and starts reporting the workspace

**Shipped.** Three asks from watching the pane during a run, all in `WorkspaceViewModel`. 488
tests green, +10.

**The bug behind all three.** The tree was built from the change log, so it showed what the
*harness had recorded*, not what the workspace *held*. `dotnet new` writes three files and
`DotnetProjectTool` records one — the other two existed on disk and nowhere on screen until
someone pressed Refresh. And the green was per-session, so the previous run's colouring was still
on the tree while the next run was being read.

**Decided**

- **Two sources, answering two different questions.** A `FileSystemWatcher` says what the
  workspace *contains*; the change log says what *this run did to it*. Keeping them separate is
  what lets a file appear the moment its path exists — whoever made it, and whether or not
  anything has finished writing to it — while green still means "this run touched it" and nothing
  weaker.
- **Watcher events are "look at this path again", not facts.** The drain asks the file system
  what is actually there rather than trusting the event's own verb. That single choice is what
  makes create-then-delete, rename, and a file still open for writing all come out right with no
  special case for any of them. Names are watched, not content: a create, a delete and a rename
  change the shape of the tree, and a write does not.
- **Deny globs are applied on the watcher thread, before anything is posted.** A build writes
  thousands of paths under `bin/` and `obj/`; forwarding them would cost thousands of posts to
  the UI thread to decide thousands of times to do nothing. The drain is posted once per burst at
  `Background` priority for the same reason — a checkout is one tree edit, not ten thousand.
- **The run id is latched, not passed.** `BeginRun()` runs when Run is pressed, and at that
  moment there is no run id: the loop mints it. So the pane clears the marking and latches onto
  the first change the run produces, ignoring every other run's. The alternative — plumbing a run
  id from the loop back into a view model — would put harness bookkeeping in the pane's
  constructor to learn something the first change already carries.
- **Folders start open.** A tree that starts closed shows one row per top-level folder, which is
  a pane whose whole purpose is hidden behind a disclosure triangle.

**Worth knowing**

- `ChangeLog.Update` preserves a change's original run id. That is what makes reverting this
  run's work still unmark the file, however long after the run it happens — the per-run filter
  would otherwise drop the revert on the floor and leave the file green forever.
- `Remove` drops the whole subtree from the index, not just the node. An index still holding
  nodes nothing can reach would let a recreated file adopt the stats of the deleted one.
- `OnChanged` now records inline when it is already on the UI thread. The Changes surface raises
  changes from the UI thread on a manual apply or revert, where the dispatcher hop only meant the
  tree lagged its own window by a turn.
- **`Dispatcher.CurrentDispatcher` gives you a queue with no loop.** Anything posted to it sits
  there forever unless something pumps — fine for the composition tests, which post nothing, and
  the whole difficulty for anything watcher-driven. `UiThread.Pump` pushes a frame and posts its
  own exit at `Background`, so it drains what is already in front of it. Ten tests driving the
  real watcher over a real temp directory run in ~600 ms and were stable over five consecutive
  runs before the suite was trusted.

**Open**

- The tree removes a node when its file leaves the disk, including a file the run deleted on
  purpose. That is right — the tree shows the workspace, and the Changes surface is where
  deletions live — but it means `file_operation delete` is invisible in the pane. Worth revisiting
  if it reads as a lost change rather than a completed one.
- Batch 2 of the tool work (`apply_patch`, `find_symbol`, `read_file(outline:)`) is still planned
  and unbuilt, still needing ~1,700 characters of schema against ~450 of headroom.

---

## 2026-08-04 — The first run that finished, and what the budget test said about tools

**Shipped.** Tasks 49 and 50, and two defects found by reading a run that *worked*. 478 tests
green across all five assemblies — the WPF project rebuilt and is verified against this tree
again, which it had not been since the previous entry.

**The run.** `8a77ee00`: **19 steps, Completed, 117k tokens, 4m15, zero failed tool calls.** The
goal was a function that sorts doubles descending and multiplies by six; it produced that, a test
project, five passing tests and a solution that builds. Set against the two before it — 30 steps
to StepLimit with 257k and 220k tokens, and no tests written at all — the harness work is what
changed, because nothing about the model did.

Three things the transcript proves rather than suggests:

- **Line endings.** Step 5's `oldText` is `namespace MyMathLib;\n\npublic class Class1\n{\n\n}` —
  LF — against a file `dotnet new` wrote as CRLF. That is byte-for-byte the call that failed
  seventeen consecutive times a run earlier. It succeeded first try.
- **Argument logging.** That `oldText` was read straight out of the log. Two analyses before it,
  the same argument had to be inferred from bytes on disk.
- **The MSB1003 message steered the agent.** Step 12 built `"."`, got back *"'.' is not a project
  or solution… use list_projects to see what this repository holds"*, and answered it by creating
  a solution at steps 13–15, which made 16 and 17 work. The harness taught the model its way out
  of a dead end. That is what "errors are observations" is supposed to look like.

**Decided**

- **Nine proposed tools became four schemas, because the schemas were measured.** The outside
  review's P0–P2 list would have added nine top-level tools. Step-0 requests across five runs put
  a tool at roughly 300 tokens, re-sent every call, against an assembled conversation of about
  130 — schemas are **96% of a step-0 request**. Nine would have cost ~2,700 tokens on every
  step of every run. So `delete_file`/`move_file`/`revert_file` became verbs on one
  `file_operation`, `list_tests` will be a flag on `run_tests`, and formatting a verb on
  `dotnet_project`. Capability belongs on the tools that already exist. This is the same
  reasoning `dotnet_project` itself was built on.
- **`PromptBudgetTests` caught it, and its instruction was followed rather than its number
  edited.** The test says the question on failure is not "what should the number be" but "is this
  tool worth 200 tokens on every step of every run". Answering it found that
  **`dotnet_project` was the most expensive tool in the harness at 1,818 characters** — larger
  than `update_todos`, and written by this project three days ago. Trimming it and three other
  descriptions took the total from 14,448 to 13,547, about 225 tokens off every step. Only then
  was the ceiling raised, to 14,000, with the new per-tool figures written into the test.
- **A successful run is worth reading too.** Both defects fixed this session came out of the run
  that finished, not one that failed. `NewSolution` given `src/MyMathLib.sln` built a *directory*
  of that name holding `MyMathLib.sln.slnx` — it worked by accident, and nearly-right that
  survives a whole run is the kind that reaches the next person unexamined. And a build that hit
  MSB1003 and compiled nothing logged as `build:Succeeded`, because the *call* had succeeded.

**Worth knowing**

- `ToolCallStatus` is about the call, not the outcome, and a failed build deliberately returns
  `ok: true` — a handled outcome is not a tool fault. That is right, and it made the console line
  misleading, so the step line now carries the observation's own summary. It is a separate field
  on `ToolCallRecord` rather than parsed back out of `Result`, because content redaction blanks
  the result entirely and would take the summary with it — losing the line exactly when the log
  matters most.
- **`file_operation` and `list_changes` were registered and never called** in that run. They cost
  about 174 tokens on every request and returned nothing. The task needed neither; the
  nested-project hazard is what `move` exists for. Worth recording rather than leaving behind a
  claim of usefulness the transcript does not support.

**Open**

- Batch 2 — `apply_patch`, `find_symbol`, `read_file(outline:)` — is planned and unbuilt. It has
  about 450 characters of schema headroom and will need roughly 1,700, so it has to pay for
  itself: `update_todos` (1,356) and `grep` (1,191) are the untouched candidates.
- `AddToSolution` takes one project per call; three steps of the run were one operation.
- `GlassCoderTest/src/MyMathLib.sln/` still holds the misshapen solution the fixed bug produced.
- Tasks 48 and 53 remain decisions rather than work: `find_references` needs a real MSBuild
  workspace or it inherits the false-negative problem, and package knowledge is not worth
  shipping without record/replay.

---

## 2026-08-04 — Two failed runs, and the six-plus-five fixes they bought

**Shipped.** Tasks 44 and 45, both written from transcripts rather than from guesses. 425 tests
green across Core, Tools, Models and Lab. The 34 WPF tests could not be rebuilt at the end of the
session — the running app and Visual Studio hold `GlassCoder.Core.dll` and `GlassCoder.Tools.dll`
in the WPF output folder — so they are **unverified against this tree**. Close both and rebuild
before trusting a run: the binaries in `bin/Debug/net10.0-windows/` are older than this commit.

**The method is the point.** Both tasks came from reading `glasscoder-20260804.jsonl` for a run
that failed, finding the step where the harness rather than the model went wrong, and fixing that.
Every change below names the step it came from. This is the first time the transcript has paid for
itself as a design input rather than as a debugging aid, and it is worth keeping up.

**Run one** (`bee2e874`, 30 steps, 257k tokens, StepLimit) was asked to add unit tests to a tree
whose projects live under `src/` with no root solution. It produced **no tests at all**, with
tool-call validity at 100 %. The model was never at fault — it wrote a correct test project and
the harness refused to let it write a single test file. Four causes, all harness:

- **The pre-write compile gate rejected correct code.** `RoslynCodeAnalyzer` scavenges its
  reference set from build output rather than evaluating the project file, so a project whose
  dependencies have not been built yet reports CS0246 for every type it imports. `create_file`
  turned that into "nothing has been written", three times, on a file whose `using Utils;` was
  right. It now returns `Inconclusive` when it can see its reference set is incomplete — the
  machinery already existed and simply was not used for this case.
- **The compile rung built `"."`, always.** `AgentLoop` never set `VerificationRequest.ProjectPath`
  and the record's default was `"."`, so every edit was followed by `MSB1003` in 330 ms — while
  the `build` *tool*, which takes a path, succeeded on the same tree in the same run. New
  `ProjectLocator` resolves owning project → root solution → sole project → nothing, and nothing
  means skip rather than fail.
- **Nothing could manipulate a project.** Scaffolding meant hand-writing `.csproj` XML through
  `edit_file`, and one of those edits failed outright. New `dotnet_project` wraps the SDK.
- **Eight builds in thirty steps**, three consecutive with no edit between them. New `BuildCache`,
  invalidated by the change log and by hand from `dotnet_project`.

**Run two** (`bb0af8f6`) cleared all of that — `list_projects` at step 1, `dotnet_project` at step
2, a real compile rung passing in 2.2 s — and then failed anyway, on **seventeen consecutive
`edit_file` failures against a seven-line file**. The file came from `dotnet new` and held CRLF;
the model emitted LF; the match was ordinal. Nothing the model could have done would have worked.

**Decided**

- **A tool that promises exactness must be fed by a tool that delivers it.** The real defect was
  not the ordinal match on its own — it was that `read_file` read with `ReadAllLines` and rejoined
  with `Environment.NewLine`, handing the model a *reconstruction* while `edit_file` demanded the
  original. Fixing only the matcher would have left the contract broken in the other direction.
  Both were changed together, and `read_file` now reports `LineEndings` and `ClippedLines`.
- **Match flexibly, write consistently.** Normalising for the match is half the fix. The one edit
  that did land in run two left a bare `\n` inside a CRLF file, so replacements now adopt the
  file's own ending.
- **`create_file` gained `overwrite: true`, and the doc comment that said it never would is gone.**
  Creation and modification stayed separate verbs for a long time on purpose, but that left no way
  to replace a generated stub — which is exactly the trap run two never escaped. Explicit, defaults
  to false, and goes through the same change log, pre-write check and approval gate.
- **A valid call that cannot be satisfied has to count toward something.** `MaxConsecutiveInvalid
  ToolCalls` counts calls the registry could not *bind*; these bound and executed perfectly.
  Nothing counted them, which is how a run ground through seventeen with validity reading 100 %.
  New `AgentStopReason.RepeatedToolFailure` and `Agent:MaxIdenticalToolFailures` (nudge at 3, stop
  at 8), kept deliberately distinct so the validity metric stays honest — a test asserts the rate
  is still 1.0 when the new limit trips.
- **The step budget is told to the model, once.** Run one spent its last five steps rebuilding an
  unchanged tree; it could not pace itself against a ceiling nothing had mentioned. Sent at a
  quarter remaining, floored at three, because repeating it would spend the budget it warns about.

**Worth knowing**

- **Tool-call arguments were not in the transcript.** They arrive as `JsonElement`, whose public
  surface is its kind rather than its content, so the log recorded `{"ValueKind":"String"}` and the
  value was gone. Two diagnoses in this session had to infer an argument from bytes on disk before
  `ToolRegistry` was taught to unwrap them. CLAUDE.md §9 has required this all along.
- **`CompileAsync` had only ever been handed a directory.** Now that it receives a resolved build
  target it can get a `.csproj`, and enumerating a file as a directory throws. Caught by the test
  for the `ProjectPath` override, not by a run.
- **`ConfigurationBinder` appends to get-only collections rather than replacing them**, so
  `FileReviewOptions.AllowedTools` is settable — otherwise "restrict the reviewer to Read" would
  silently leave Grep and Glob on.

**Open**

- `GlassCoderTest` carries damage from run two: `src/MyMathLib/Class1.cs` has mixed line endings
  and a stray `// test` comment. Fine as a test of the new matcher, not a clean starting point.
- The nesting hazard `list_projects` now reports — a project directory containing another project,
  so the SDK glob compiles the inner sources into the outer — is *diagnosable* but not fixable by
  the agent, which has no move or delete tool. That is the next gap.

---

## 2026-08-04 — A second opinion on one file, from headless Claude Code

**Shipped.** Task 43: a Review button on the file viewer that asks headless Claude Code what is
wrong with the file, shows the report beside the code, and writes the actions you tick to a
Markdown work order under `.glasscoder/reviews`.

**Decided**

- **A subprocess, not the model seam — the one deliberate exception to CLAUDE.md §4.** The seam
  sends one file's text. A review of `WorkspaceViewModel.cs` that cannot open `WorkspacePane.xaml`
  cannot tell whether the command it is reading is bound to anything. The CLI brings its own agent
  loop and file tools, so the reviewer opens the callers, the types and the tests first. The
  alternative was considered and rejected on that single ground.
- **The allow-list is the safety argument.** `--allowedTools Read,Grep,Glob` with
  `--permission-mode plan`: the subprocess can read and search the workspace and can do nothing
  else to it. It runs outside the sandbox for the same reason `GitTool` does (task 40) — the
  sandbox has neither network nor credentials. `FileReviewerTests` asserts the allow-list so a
  tool cannot quietly join it.
- **The two-field answer is enforced by `--json-schema`, not asked for in prose.** A prompt-JSON
  fallback stays for older CLIs. Verified against 2.1.221: `--json-schema` is present,
  `--max-turns` is *not*, so the run is bounded by `--max-budget-usd` and the process timeout.
- **Not gated on `Critique:Enabled`.** That ships false, and sharing its switch would grey the
  button out on every fresh install for a feature that is not part of the verification ladder.
- **The API key is not injected unless configured.** The CLI has its own credentials; handing it a
  key it did not ask for silently moves where the run is billed.
- **Ported from `ClaudeContextGenerator3`'s `IntentAgentRunner`** rather than designed fresh — the
  CLI probe, the argument assembly, the envelope parsing and the stderr redaction are all proven
  there. Worth remembering that sibling exists.

**Worth knowing**

The work-order format writes *every* proposal with `[x]` marking the accepted ones, not just the
accepted ones. The rejected proposals are the context that explains the accepted ones, and the
consumer's rule stays "do the ticked ones". `ReviewActionFile.TryParse` ships with the renderer so
the round-trip is provable now, while the format is still cheap to change.

**Open**

Nothing consumes the work order yet — composing a goal from the ticked items is a separate task,
deliberately left until the format settled. And **a live review has still never run end to end**:
the sandbox blocks the CLI's OAuth refresh, so it returns `Not logged in`. The failure path is
proven; the success path is not.

---

## 2026-08-03 — An icon, and the generator that made it

**Shipped.** The app had no icon at all - no `.ico`, no `ApplicationIcon`, no `Icon` on any
window - so every title bar, the taskbar and Alt-Tab showed the default shell icon.
`src/GlassCoder.Wpf/Assets/glasscoder.ico` now carries the mark at ten sizes, and
`tools/IconGen` is the source that renders it. 361 tests green.

**Decided**

- **The mark is drawn from the house language rather than invented.** The kintsunai logo is
  kintsugi: pale ceramic plates joined by gold seams. The icon is a pane of glass whose fracture
  has been filled with gold, where the seam takes the shape of a terminal prompt, `>_`. Glass
  because the loop is meant to be visible, gold in the seam for the house, the prompt because
  without it a bare chevron is read as an arrow - which is not a guess, it is what the first three
  renderings actually looked like. The rejected passes are written down in the tool's README so the
  next person does not repeat them.
- **Each size is rendered, not scaled.** One 256px bitmap downsampled to 16 is a grey smudge. Every
  size comes from the same unit-square geometry with its own weights, and detail drops out as it
  shrinks: gloss below 24px, keyline below 32, molten highlight below 96, and the vein taper
  flattens toward uniform so the tips do not thin to nothing.
- **`ApplicationIcon` alone, no XAML.** A WPF `Window` with no `Icon` of its own falls back to the
  executable's, so both windows follow from one line in the csproj and neither has to name the file.
- **The generator is in the tree but out of the solution.** A committed binary with no source is
  unmaintainable - no new sizes, no adjustments. But it builds a brand asset that changes about
  once a year, and putting it in `GlassCoder.sln` would run it through every build and every CI
  pass for nothing. `GlassCoder.sln` lists projects explicitly, so `tools/` is simply never built.

**Worth knowing**

`System.IO` is *not* in the implicit-using set for a `UseWPF` project, though it is for a plain
console one. Stripping it as redundant is a build break that only shows up on the WPF-flavoured
project.

---

## 2026-08-03 — The drafter role, retired to a comment

**Shipped.** `Models:Roles:drafter` is commented out in `config/appsettings.json`
rather than deleted, and the DGX Spark guide no longer contradicts itself about
what standing one up would cost. No code changed; 361 tests green.

**Why it was ever there**, because the trace is not obvious from the source and
took a git archaeology pass to recover. `drafter` entered in the first
implementation commit (`1382d58`, tasks 1–10) because workplan task 4 said "one
per served role (`worker`, `drafter`, `critic`)" — and that phrasing came from
the hardware plan in `LocalAICodingAgent-LearningGuide.md`, where a drafter is a
real thing: the 480B model that handles planning and hard edits in an 8-GPU
serving layout. It was a *serving* role that got copied into a *harness* role
list. `ModelRoles.cs` has exactly one commit in its whole history, and this file
had never once mentioned the role — that silence, next to `critic-remote`'s four
entries, is the tell. One was built; the other was only declared.

**Decided**

- **The reason to retire it is the connection check, not the memory.** Clients
  are built lazily (`GetOrAdd` inside `GetClient`), so a configured-but-uncalled
  role never opens a socket and never costs a byte. What it did cost was
  `TestAllAsync`, which probes *every* configured role: with nothing serving
  :8002, "Test all" reported a standing failure forever. A check that is always
  partly red is a check that stops being read, which defeats the reason it was
  built. That is the whole argument — "it wastes memory" was never true.
- **Commented, not deleted.** The block is the only place a reader learns the
  intended shape and that :8002 is the port the serving layout reserves, and
  ladder phase 4 still plans to point the harness at a larger drafter. Deleting
  it would move that knowledge into prose only. The binder skips comments, so
  the cost of keeping it is zero.
- **`ModelRoles.Drafter` stays.** Nothing references it, but it is a documented
  `const` that costs nothing, and `ModelRoles` already states that config may
  define any number of roles and that none of these are required. Removing it is
  a source-breaking change to a public surface that buys nothing.
- **"Remove it from the UI" turned out not to be a UI task, and that is the
  design working.** The settings dialog has no hardcoded role list — `BuildRoles`
  enumerates `Settings.Models.Roles`, and `RoleNames` feeds the three editable
  combo boxes. Dropping the config entry removed the row and all three dropdown
  entries with no XAML, ViewModel or test change. Worth writing down because the
  next role question will sound like a UI change too, and won't be one.

**The thing that will surprise you later**

Editing `appsettings.json` does **not** remove the drafter from a machine that
has ever saved settings. Configuration layering is additive per key — it merges,
it never deletes — and saved settings sit *above* `appsettings.json`, while
`CollectRoles` rewrites the full `Roles` dictionary on every Save. So any
`settings.json` written before today still carries a complete drafter block and
will keep showing the row. Clearing it is the dialog's **Remove** button (enabled
whenever more than one role exists) or **Reset**. This cuts both ways: it is also
why a user who *wants* the drafter never needed us to ship it configured.

**The guide's contradiction, and what replaced it**

`dgx-spark-setup.html` said in section 4 that a second machine serving `drafter`
needs "one line of configuration and no code change", and then said in a caution
six days newer that nothing in the harness calls it. Both were still in the file.
The claim is true of relocating a role the harness *does* call, and false of this
one. It now says so explicitly: the seam is open at the configuration layer and
not at the call layer, so standing up a drafter is a harness change, not an
endpoint change.

**Open**

What a drafter is actually handed, and when. That is the missing call site and
the real content of ladder phase 4 — a decision about how work is split between
a fast worker and a slow strong model, which is exactly the kind of thing the
metrics exist to answer. Until it is made, the alias stays commented.

---

## 2026-07-28 — Settings that travel: per project, and between machines

**Shipped.** Three files now carry settings instead of one pair. The per-user
`settings.json` / `secrets.json` are unchanged; a project can carry
`.glasscoder.json` at its root; and `Export…` / `Import…` move a whole
configuration as a `.glassconfig` file with the API keys re-encrypted under a
passphrase. 361 tests green.

**Decided**

- **Copying settings never needed a feature; carrying the keys did.** The
  settings folder was already openable and `settings.json` is already plain
  JSON, so an export button over that is a wrapper around Explorer. The thing
  file-copying cannot do is the keys: DPAPI ciphertext is bound to one Windows
  account, so a copied `secrets.json` arrives decrypting to nothing. That is the
  whole justification for the export format, and it is why the passphrase is not
  optional decoration.
- **There is no "include keys in plain text" option.** Empty passphrase means
  the keys are left out. An export is exactly the kind of file that gets
  attached to a message, and a file that quietly contains a usable credential is
  how keys reach places nobody meant to send them.
- **AES-GCM rather than CBC, and PBKDF2 at 600k iterations.** GCM authenticates,
  so a wrong passphrase is *reported* rather than yielding a plausible wrong key
  that only fails later at the endpoint as a puzzling 401. All values failing to
  decrypt is therefore a certainty about the passphrase, not a guess.
- **A section belongs to the project when its values name things inside the
  repository.** Workspace, Context, Verification, VerificationLadder, Git,
  Provenance. Everything else — the served roles, the sandbox, budgets, sinks —
  describes the machine or the experiment and stays where one copy serves every
  project. One rule, not a taste, so the next section added has an obvious home.
- **The project file never carries a key, unconditionally.** Not "only when one
  is set" — the strip runs whether or not there is anything to strip, because
  `.glasscoder.json` is one `git add` from being public and a conditional is a
  thing a caller could get wrong.
- **It omits `Workspace:RepoRoot` too.** The file's location *is* the root, so an
  absolute path inside it would only be a way to be wrong after somebody clones
  the project elsewhere. The configuration layer supplies the containing
  directory instead.
- **The project layer sits in the same band as saved settings** — above the
  machine, below the environment and `--config`. A project is a saved preference
  like any other and must not redefine what an arm means.
- **Import populates, it does not apply.** The imported keys go back under DPAPI
  through the ordinary `Save`, not through a second write path that would have
  to get the same thing right twice. The workspace root is deliberately not
  imported: a path from another machine names nothing here.
- **`SettingsDocument` exists so that lifting keys out of a document has exactly
  one implementation.** Three writers now produce settings files; a second copy
  of that step would be a second chance to leave a key in one.

**The bug worth remembering**

`AddJsonFile` given an absolute path resolves a `PhysicalFileProvider` with
`ExclusionFilters.Sensitive`, which **refuses to serve dot-prefixed files**. So
`.glasscoder.json` was skipped — and skipped in silence, because the source is
optional. No error, no log line, no file: the feature simply did nothing. The
provider is now constructed explicitly with `ExclusionFilters.None`.

This was caught only because the layering test asserted the project value
actually won, rather than that the file had been written. A test that stopped at
"the file exists" would have passed.

**Verified**

Beyond the 13 new unit tests, the dialog was driven in the real window through
UI Automation: `Save to project` wrote a file whose sections were exactly
`Workspace, Context, Verification, VerificationLadder, Git, Provenance` with no
`Models`, no `ApiKey` and no `RepoRoot`; `Export…` produced `aes-gcm-pbkdf2` at
600000 iterations with no plaintext key; and that app-produced file was then
imported back to the exact key the app held — confirming the passphrase typed
into the `PasswordBox` is the one that opens it.

**Open**

- The eight tab screenshots in `docs/settings.html` predate the three new footer
  buttons. A separate footer figure documents them; regenerating all eight would
  mean re-tuning roughly thirty hand-placed callout percentages.
- `--config` is still ignored by the WPF app. The console host parses it
  (`CommandLine.cs`); `App.xaml.cs` passes `e.Args` but never a `configPath`.
  Pre-existing, and a one-line fix.
- Removing a *default* list entry still does not survive a reload — the binder
  appends to lists, so `appsettings.json` reasserts it and the deduplicating
  reader can only collapse duplicates. Pre-existing; it affects import the same
  way it already affects save.

---

## 2026-07-27 — Dark chrome around the content

**Shipped.** The surface list and the workspace pane are now dark blue
(`#3A5A7D`), framing a content area that stays light. The header keeps
`#1F2933` and was explicitly left alone. 348 tests green.

**Decided**

- **The header stays darker than the panes.** It holds the goal and the run
  controls; being the darkest thing in the window is what keeps it reading as
  the top of a hierarchy rather than a third panel. That is why `Chrome*` and
  `Pane*` are two palettes and not one.
- **The palette is `Color` resources with the brushes derived from them**, not
  brushes alone. The tree recolours selection by overriding four `SystemColors`
  brush keys, and those need raw `Color` values — as hardcoded hex they would
  have gone on matching the *old* pane colour after any recolour, silently. The
  first version of this change had exactly that bug in it.
- **Selection is templated, not merely recoloured.** The stock `ListBoxItem`
  and `TreeViewItem` paint the system highlight, a pale blue behind near-black
  text, which on a dark ground is worse than no styling at all. The list gets a
  full template (fill plus an accent bar, since a fill alone is weak at this
  contrast); the tree gets the four brush overrides instead, because its default
  template also owns the expander glyph and the indentation and neither needed
  changing. Inactive selection is styled too — the tree loses focus whenever the
  goal box is used, and a selection that vanishes then reads as a click that did
  not register.
- **The modified-file green and red are lightened here and left alone on the
  Changes surface.** `#1B5E20` and `#B00020` are chosen against white. The panes
  agree on the hue, which is the part that carries meaning; agreeing on the hex
  would only mean one of the two is invisible.

**Verified**

Every candidate was built, captured and compared as a real window rather than
reasoned about. Two traps cost a round each and are worth writing down:

- Capture with **`PrintWindow(hwnd, hdc, 2)`** — flag 2 is
  `PW_RENDERFULLCONTENT`. `CopyFromScreen` grabs whatever is on top and is
  offset by the invisible resize border; plain `PrintWindow` without flag 2
  captures a WPF window as solid black.
- Call **`SetProcessDpiAwarenessContext(-4)` before any window measurement**.
  This display runs at 125%, so a DPI-unaware process gets virtualised
  coordinates from `GetWindowRect`, sizes the bitmap in logical units, and
  `PrintWindow` then fills only the top-left corner. The tell is a capture that
  is sharp and correctly framed but missing content — 1400x950 against a real
  1550x950.

Tree selection was checked by driving UI Automation to select a node and
capturing that, rather than assuming the brush overrides took.

---

## 2026-07-27 — The window that never opened

**Shipped.** A fix for a startup deadlock, the desktop composition root pulled
out of `App.OnStartup` so it can be built by something other than the
application, and `tests/GlassCoder.Wpf.Tests` to build it. 348 tests green.
Reported as "when I launch the app from the debugger, the application hangs" —
and it hung outside the debugger too; the debugger was incidental.

**What it was.** Enabling the git tools closed a cycle in the graph:
`ChangesViewModel` takes `GitTool` so it can decide whether to show its git
controls, `GitTool` takes `IApprovalGate` so a push still asks a human, and
`WpfApprovalGate` took `ChangesViewModel` to ask with. It appeared the moment
the previous session's Git tab was used to switch the tools on — the settings
file grew `Git:Enabled: true` three minutes after that commit, and from then on
the window never appeared.

**Decided**

- **The cycle is broken at the gate, which takes `Func<ChangesViewModel>`.**
  Of the three edges that is the one that is genuinely late: the gate needs the
  view only when something is waiting on a decision, whereas the change view
  needs to know at construction whether to show its buttons, and `GitTool`
  needs a gate it can rely on. Breaking a different edge would have made a
  constructor lie about when its dependency is really used.
- **The composition root moved to `AddGlassCoderDesktop`.** Registrations that
  live inside `OnStartup` can only be exercised by starting the application,
  which is why a defect this total went out. `App.OnStartup` is now the shared
  bootstrap plus that one call, and the test makes the same two calls.
- **The test resolves under a timeout, on an STA thread.** This class of bug
  does not throw. `Microsoft.Extensions.DependencyInjection` detects cycles
  while building call sites, and a factory registration is opaque to that — so
  instead of `InvalidOperationException` the resolver recursed, its `StackGuard`
  handed the work to a thread pool thread, and that thread blocked on the
  singleton lock the resolving thread still held. Silent, at 0% CPU, with
  nothing in the log. A test calling `GetRequiredService` directly would have
  hung the run rather than failed a case, so `UiThread.Run` gives the graph 30
  seconds on a background STA thread and fails with a `TimeoutException` that
  names the likely cause.
- **`ValidateOnBuild` would not have caught this** and was not reached for. It
  builds call sites, and the cycle is invisible at that level for the same
  reason cycle detection is.
- **Tests resolve view models, never windows.** A `Window` wants a running
  `Application`, and none of this is about rendering.

**Verified**

The diagnosis came from a stack, not a reading: `dotnet-stack` against the hung
process showed the UI thread recursing through the `ChangesViewModel` factory —
five turns of the loop visible — and a second thread parked in
`Monitor.Enter_Slowpath` inside `VisitRootCache`, which is the other half of the
deadlock. Confirmed by launching with `GlassCoder__Git__Enabled=false`, which
opened the window.

The regression test was then checked against the bug rather than merely run: the
`Func<ChangesViewModel>` registration was temporarily made to resolve eagerly,
recreating the exact cycle. The git-enabled case failed on timeout, the
git-disabled case passed, and the change was reverted. A test for a hang that
has never been watched to fail is a test that might be asserting nothing.

**Still open**

The approval flow is covered as far as the graph and no further — that the gate
and the shell share one `ChangesViewModel`, not that a request reaches the strip
and a decision comes back. That needs a pumped dispatcher.

---

## 2026-07-27 — The git settings, in the dialog

**Shipped.** A Git tab in the settings dialog with every `GitOptions` value
editable — enable, executable, timeout, hooks, commit trailer, remote, both
branch lists, the gh CLI and the pull-request base branch — plus the push
approval switch, which had been added to `ApprovalOptions` in task 41 and never
given a control. 338 tests green. Prompted by "only 8 tools are mentioned at
the bottom of the window": correct, because the tools are opt-in and there was
no way to opt in short of hand-editing `appsettings.json`.

**Decided**

- **`GitOptions` joins `GlassCoderSettings` rather than getting a parallel
  editable copy.** That aggregate is deliberately built from the *real* options
  classes, so a section becomes saveable the day it is added and only its editor
  has to be written. Adding one property was the whole of the persistence work.
- **Push approval lives on the Git tab, not in the Approval group.** Approval
  for writes sits with the sandbox because that is where writes are governed;
  someone configuring a push looks for it under Git. Discoverability decided it,
  since the complaint that started this was discoverability.
- **Git settings are validated only while the tools are enabled.** A remote of
  `--mirror` should block a save when git can act on it and should be nobody's
  problem when it cannot. The checks mirror `IsSafeRefName` in the tool, so a
  name git would read as an option is refused in the dialog rather than
  surfacing later as a puzzling tool failure. An allow-list wholly contained in
  the deny-list is refused too — it can only ever mean "nothing may be pushed".
- **Both branch lists are deduplicated on read**, joining the existing set. The
  binder appends to a list that already holds defaults, so without it a list
  doubles on every visit to the dialog. Ours default empty and would not have
  grown yet; they will the moment anyone gives them a default.

**Verified**

The dialog was opened through UI Automation and its tabs enumerated — Models,
Workspace, Agent, Verification, Sandbox, **Git**, Logging, Telemetry — so the
tab genuinely renders rather than merely compiling. A settings file carrying
`Git:Enabled` was then fed to the console host, which advertised all five git
tools: the whole chain from saved file to registered tool, not just the halves.

**Then, the same day: the bash switch too.**

`Sandbox:EnableBashTool` became a real property on `SandboxOptions` and got a
checkbox in the Sandbox tab, beside the guardrails that decide whether bash can
run at all. It had been read straight from configuration with `GetValue` and
existed nowhere as a property, so it could be set but never saved.

- **Both opt-in keys are now built from `nameof`.** `$"{SandboxOptions.
  SectionName}:{nameof(SandboxOptions.EnableBashTool)}"` cannot drift from the
  property the settings file writes; the two literal strings could, silently,
  and the failure mode is a capability that quietly does not appear.
- **`ToolRegistrationTests` is new, and covers a gap that predates all of
  this**: nothing had ever asserted which tools are advertised, or that either
  opt-in key is spelled the way the settings file spells it. It fakes
  `ICommandExecutor` first so `TryAddSingleton` leaves it alone and no test
  reaches for a Docker daemon.
- Verified the same way as the git tab: the Sandbox tab was opened through UI
  Automation and its checkboxes enumerated (the new one among them), then a
  settings file carrying the switch was fed to the console host, which
  advertised `bash`.

---

## 2026-07-27 — Every saved setting was being discarded at startup

**Shipped.** A one-character-class bug with a wide blast radius: saved settings
were layered *underneath* `appsettings.json` instead of over it, so everything
the settings dialog and the workspace pane ever wrote was read and then
overruled. Reported as "the project points at `bin\Debug\net10.0-windows`, and
choosing the right folder does not survive a restart". 333 tests green.

**What was wrong**

`AddGlassCoderUserSettings` inserted the user settings file ahead of the *first*
`EnvironmentVariablesConfigurationSource` it found. `HostApplicationBuilder`
registers **two**: the `DOTNET_`-prefixed host source, which sits *before*
`appsettings.json`, and the unprefixed application source after it. The scan
stopped at the first, so saved settings landed at index 1 and `appsettings.json`
at index 4 — and later sources win. Every saved value that `appsettings.json`
also mentions was silently discarded; only keys absent from it (and the API
keys, arriving through a sibling in-memory source) ever took effect.

The workspace root made it visible because `appsettings.json` says `"."`, which
`PathGuard` resolves against the *process working directory* — the executable's
own folder for a double-clicked window.

**Decided**

- **Scan backwards for the last environment source.** That restores the
  documented intent — saved settings beat `appsettings.json`, lose to
  environment variables and `--config` — and it is now stated in the doc
  comment as load-bearing rather than incidental.
- **The old test could not have caught this.** It built a hand-rolled
  `ConfigurationBuilder` with one environment source at the end, a shape that
  does not exist in production. The replacement drives the real
  `Host.CreateApplicationBuilder` with a real `appsettings.json` and a real
  saved file; reverting the fix fails it and nothing else.
- **`"."` stays working-directory for the console host and is discovered for
  the desktop.** `cd` into the repo then run is the right contract for a CLI
  and the wrong one for a window nobody launches from a shell. So
  `WorkspaceRootLocator` walks up from the executable for `.git` or a solution
  file, and the WPF app applies it *only* when no layer supplied a real root —
  anything chosen, saved or exported still wins. Outside a checkout it finds
  nothing and says so rather than guessing.
- **Both front ends now log the workspace root at startup.** The generic host
  announces its content root and nothing announced this one, which is exactly
  how a root silently resolving to build output survived unnoticed in an
  application whose first-class claim is instrumentation.

**Open**

- Worth auditing whether any behaviour previously attributed to configuration
  was really this bug — every dialog-saved endpoint, budget and sandbox mode
  was inert until now.

---

## 2026-07-27 — Git tools, step 3: pull requests and the manual path (workplan task 42)

**Shipped.** `create_pull_request` opens a GitHub PR for the current branch
through the `gh` CLI, behind the same approval gate as push. The changes pane
grew a git strip — commit message box, Commit and Push — that calls the very
same tool methods the model calls, and every button press lands in the
transcript as its own step. 323 tests green, build clean, app verified to
launch with git both disabled and enabled. Tasks 40–42 are closed; only 38
remains open.

**Decided**

- **`gh`, not Octokit.** The CLI already holds the credentials via `gh auth`,
  so GlassCoder still holds no token of its own — the same bargain step 1
  struck with the credential manager. Octokit would have meant a PAT this
  application stores, plus a new dependency, to reimplement what `gh pr
  create` already does. The cost is a second host prerequisite, which the
  failure path names explicitly rather than leaving as a mystery exit code.
- **No `IGitService` was extracted.** `GitTool` *is* the service: its methods
  already return `ToolObservation<T>`, which carries exactly the `Ok`,
  `Summary` and `Error` the UI wants. An interface mirroring the class one for
  one would be ceremony, and the codebase already set the precedent of driving
  tools directly — the verification ladder calls `build` and `run_tests`
  without going through the model-facing registry.
- **The buttons are the same code path, so the guardrails cannot diverge.** A
  manual push still asks the approval gate; a manual commit still filters
  staging through the writable set. Nothing about pressing a button makes the
  action more trusted than the model asking for it.
- **Manual actions are logged as `Role: "human"` steps.** They go through
  `IStepLogger`, which is the `TranscriptBus` — so they reach the durable
  JSONL *and* the live transcript view. Outside a run `RunContext.Current`
  yields `no-run`/`no-task`, which is honest: the action belonged to a person,
  not a run, and it therefore contributes to no run's metrics.
- **The buttons stand down mid-run.** The shell pushes `IsRunning` into the
  pane. Committing a tree the agent has not finished changing would record
  work in progress as though it were finished.
- **A pull request refuses to describe unpushed commits.** Ahead-of-upstream
  means the PR would show reviewers something other than what the agent
  built, so it errors with a "run git_push first" hint rather than opening
  something misleading.
- **`--flag=value` everywhere in the gh invocation.** A title beginning with a
  dash cannot then be parsed as an option — the same class of defence as
  `IsSafeRefName` on the git side.

**Open**

- Task 38 (measure the dormant capabilities) is the last one standing.
- The manual git strip has no "sync" or "open PR" button; those stayed
  model-only until there is a reason to widen the surface.
- Manual steps use their own index counter, so a transcript containing both
  manual and run steps has two independent sequences. Harmless for filtering,
  slightly odd if read as one timeline.
- `gh` is a second host prerequisite alongside git, and nothing checks for it
  until a PR is attempted.

---

## 2026-07-27 — Git tools, step 2: sync and push, behind a human (workplan task 41)

**Shipped.** The outward-facing half: `git_sync` (pull --rebase onto the
upstream, clean tree required, conflicts auto-aborted and reported) and
`git_push` (current branch to the configured remote, gated by human approval).
The approval seam now has an action shape — `AgentAction` +
`RequestActionAsync` — beside the diff shape, `RequireApprovalForPush`
defaults to true, and the WPF changes pane shows a push approval with the
outgoing commits where the diff would be. 314 tests green, build clean.

**Decided**

- **The approval policy lives in the gates, not the tool.** `GitTool` always
  asks `IApprovalGate`; `AutoApprovalGate` and `WpfApprovalGate` each consult
  `RequireApprovalForPush`, exactly mirroring the write path. So the headless
  host fails closed out of the box — a bare `GitTool` with no interactive gate
  cannot push at all — and a test proves it.
- **Push approval is default-on; write approval stays default-off.** A write
  can be reverted from the change log; a push has left the machine. The
  asymmetry is the point, and it is written into the options' doc comments.
- **A conflicted sync aborts itself.** The agent has no tool to resolve or
  abort a rebase, so leaving one in progress would wedge the repository. The
  tree comes back exactly as it was, the conflicted files are named in a
  `merge_conflict` observation, and reconciling is explicitly a human's call.
- **Branch policy is two lists, checked before anyone is asked.**
  `ProtectedBranches` (deny, wins) and `PushableBranches` (allow, empty =
  any); a refusal is `branch_not_allowed` and never consumes a human approval.
  There is no force flag and no free-form refspec anywhere in the schema, so
  the lists plus the configured remote are the entire policy surface.
- **The push approval reuses the changes strip wholesale.** `PendingApproval`
  now carries either a change or an action; an action's detail lines render
  through the existing diff template as context lines. Same buttons, same
  timeout-is-refusal, no new UI surface to maintain.
- **Failure hints teach the loop.** Auth failures hint at the host credential
  manager (GlassCoder still holds no tokens); non-fast-forward rejections hint
  at `git_sync`; `git_sync` without an upstream hints that the first
  `git_push` sets it (`-u`).

**Open**

- Step 3 (task 42): `create_pull_request` and manual Commit/Push buttons over
  the same code path, plus logging button-initiated actions into the run
  record.
- Sync counts movement by before/after SHA, not "commits pulled" — a rebase
  makes that number honest to compute only with more plumbing than it is
  worth so far.
- The commit SHA still is not tied into `IChangeLog`; unchanged from step 1.

---

## 2026-07-27 — Git tools, step 1: status and commit (workplan task 40)

**Shipped.** The agent can now see and record its work in version control:
`git_status` (branch, ahead/behind, staged/unstaged/untracked/conflicted, capped
file list from `--porcelain=v2`) and `git_commit` (stage-all filtered through
the writable allow-list, then commit). Opt-in via `GlassCoder:Git:Enabled`, off
by default like bash. 296 tests green, build clean. Tasks 41 (sync/push behind
approval) and 42 (PRs, UI buttons) hold the rest of the researched plan.

**Decided**

- **Git runs on the host through `IProcessRunner`, not in the sandbox and not
  via LibGit2Sharp.** The container has no network and no credentials — both
  are the point of the later push step — and LibGit2Sharp's authentication
  story would make GlassCoder hold tokens the credential manager already
  holds. What makes host execution defensible: every invocation is a fixed
  argument list (no shell), and nothing here executes repository code.
- **Hooks are off by default** (`-c core.hooksPath=/dev/null`, understood by
  git for Windows too). A pre-commit hook is arbitrary code the agent may just
  have written, running on the host outside the sandbox — the one way a "safe"
  git tool becomes as privileged as `build`. `AllowHooks` turns them back on.
- **The writable set is the staging boundary.** `stageAll` resolves every
  candidate through the path guard's write check and reports how many were
  left out; the deny globs (bin, obj, .git) fall out of the same check.
- **Conflicted paths are never auto-staged** — staging one marks the conflict
  resolved, and that is a judgement the agent must make explicitly. A commit
  attempted mid-conflict fails with git's own error as the observation.
- **Prompts are disabled** (`GIT_TERMINAL_PROMPT=0`, `GCM_INTERACTIVE=never`),
  so a missing credential or identity is a fast, typed failure instead of a
  hung loop step. New stable error code: `git_unavailable` (git missing, or
  not a repository).
- **Provenance trailer on by default:** every agent commit carries a
  `Co-Authored-By: GlassCoder` paragraph (configurable, empty disables) — the
  phase-6 stamping idea applied where it is cheapest.

**Open**

- Step 2 (task 41): `git_sync` and `git_push` need the approval seam
  generalised first — `IApprovalGate` is shaped around a `CodeChange` diff and
  a push approval is an action, not a diff.
- Step 3 (task 42): `create_pull_request` and manual Commit/Push buttons over
  the same code path.
- The commit SHA is logged but not yet tied into `IChangeLog` or the run
  record; worth doing when the change log meets task 41.

---

## 2026-07-27 — The workspace pane (workplan task 39)

**Shipped.** A right-hand pane on the shell: the project folder on top, the file
tree below. Files with an applied change this session show in green with their
net `+added −removed` line counts, updated live from the change log, with the
folders above them auto-expanded. Browse… picks a new project folder,
persists it through the user settings store, and offers the restart that makes
it the root in force. 280 tests green, build clean.

**Decided**

- **Folder selection is save-and-restart, not runtime re-rooting.** The path
  guard, the sandbox mounts and the context all rooted themselves at startup,
  and the whole configuration model is deliberately bind-once. A pane that
  re-rooted just the tree would show a folder the agent is not in; re-rooting
  everything live is a real architectural change (see Open). So the tree always
  shows the active root, and a chosen folder becomes a pending strip with a
  Restart button — the same contract as the settings dialog.
- **Counts are net, not summed.** `FileChangeSummary` diffs the first applied
  change's before-text against the last applied change's after-text per file. A
  line written and then rewritten counts once; an applied-then-reverted change
  leaves `Applied` and drops out on its own; edits that cancel out exactly
  still report the file, at `+0 −0` — touched-but-net-nothing is a fact, and
  the rollup does not editorialise it away.
- **The tree hides exactly what the deny globs hide.** The pane builds its
  filter from `Workspace:DeniedGlobs`, so it and the path guard never disagree
  about what the workspace contains. Directories are pruned with a probe-child
  match — the globs are of the "everything under here" shape, and enumerating
  `bin/` only to hide it would be the slowest way to say nothing.
- **The folder picker went behind `IDesktopShell`.** Alongside `OpenFolder` and
  `Restart`: view models stay free of dialog classes, and the seam's doc
  comment now says "what the view models need" rather than counting to two.
- **Rollup arithmetic lives in `GlassCoder.Tools`, not the view model.** There
  is no WPF test project, and the one part of this feature with real
  correctness content is the counting - so it sits next to `ChangeLog` and is
  tested in `GlassCoder.Tools.Tests`.

**Open**

- Runtime workspace switching (no restart) would need a re-rootable
  `PathGuard`, recreated sandbox mounts and an invalidated change log — a
  separate task if restart friction ever matters.
- Edits made outside the agent are invisible to the tree until Refresh; a
  `FileSystemWatcher` was deliberately left out of v1.
- Directory nodes do not roll up their children's counts — an easy add if
  wanted. (The pane's fixed width, noted here first, became a splitter the
  same day: the shell's centre is now a Grid so the pane edge drags.)

---

## 2026-07-27 — The critic's transport, and the review on the record (workplan task 37)

**Shipped.** A per-role `Transport` setting: `critic-remote` now speaks Anthropic's
`/v1/messages` against `api.anthropic.com` (model `claude-opus-5`) out of the box,
with the OpenAI-compatible shape still one config switch away. The post-run
review is persisted verbatim into the JSONL transcript as a `ReviewRecord` —
role, every vote with its reason and availability, tokens, cost, duration — and
replays with its run. The connection check probes both transports. 272 tests
green, build clean. Workplan task 37 is closed; only 38 remains open.

**Decided**

- **The transport is the official Anthropic SDK, not a hand-rolled client.** The
  `Anthropic` package ships a first-party `IChatClient` adapter
  (`AsIChatClient`), so the whole thing is a second branch in
  `ChatClientFactory` rather than a wire format we would own the parsing of.
  The SDK also brings retries, typed errors and the versioned `anthropic-version`
  header for free.
- **Anthropic-transport endpoints are host roots, not `/v1` bases.** The SDK
  appends `/v1/messages` itself, so `https://api.anthropic.com` is the whole
  endpoint. The settings hint and the config comments say which convention each
  transport uses, because a `/v1` suffix here would produce `/v1/v1/...` and a
  404 that looks like an outage.
- **Sampling parameters are dropped, never forwarded.** Current Anthropic models
  reject `temperature` and `top_p` with a 400 rather than ignoring them, and the
  critic panel pins temperature 0 — the right habit for a local critic and a
  fatal one here. The transport's role defaults null them out, so which oracle a
  role addresses stays a config choice instead of a crash.
- **A refusal is an empty answer, not an exception.** The API's safety
  classifiers can decline a request with a successful HTTP 200, `stop_reason`
  "refusal" and no content. Through the critic panel's existing parse that reads
  as "the critic returned nothing" — a failure to judge, a non-vote, outside the
  quorum. The fake server has a refusal case so this stays true by test rather
  than by luck.
- **The review is its own transcript record, not a field on the run record.**
  `RunRecord` closes before the review runs — the review judges the finished
  run, so it cannot ride the record of the run it judges. `ReviewRecord` is a
  third record type beside steps and runs, routed and redacted the same way
  (a critic quotes the diff it judged, so its words fall under the content
  switch), parsed back by `TranscriptReader`, and rendered by `ToText`.
- **Persistence lives in `RunReviewer`, not the view model.** Whoever asks for a
  review — the desktop app today, the console host tomorrow — gets the record
  written, because the component that produced the opinion is the one that
  records it. Early-outs (review off, limit-stopped run, no changes) persist
  nothing: no critique ran, and an empty record would claim one had.
- **The critique rung's config keeps meaning what it meant.** Existing roles
  default to `Transport: OpenAI`, so no configuration changes behavior silently;
  the shipped `critic-remote` opts into the new transport explicitly.

**Open**

- **`docs/NewFeatures/claude-second-opinion.html` still describes the transport
  as missing.** The design note predates this session; its "what would have to
  land" section is now history and should be rewritten as a description, the way
  it was after the 2026-07-24 session.
- The review strip shows the review it always showed; it does not yet indicate
  that the critique is on the record, nor is there a UI to browse past reviews.
  The transcript view reads step records only — `ReviewRecorded` is on the bus
  for whoever adds that.
- The in-loop critique (rung 6, task 36) records its verdict in the step's
  verification summary but not as a full vote-by-vote record. If measurement in
  task 38 makes rung 6 interesting, it deserves the same `ReviewRecord`
  treatment.
- Task 38 — enabling and measuring the dormant capabilities — is now unblocked
  on both of its prerequisites.

---

## 2026-07-27 — The ladder in the loop (workplan task 36)

**Shipped.** The controller loop now climbs the verification ladder after every
step that applied a change: syntax on the changed file, compile, analyzers,
tests, and rung 6 when critique is enabled. The report goes back to the model
as an observation, lands in the step record, is stamped onto the change-log
entries that caused it, and moves the recovery and compile-error metrics.
`RunBudget` gained its second price table. 263 tests green, build clean.
Workplan task 36 (added today, with 37 and 38) is closed.

**Decided**

- **The failure policy is correction, not rejection.** A failed climb does not
  fail the step, revert the change, or summon a human; the summary goes back as
  a user-role observation and the loop carries on. The write tools already
  refuse what the in-memory check can prove broken — what the ladder catches
  here is *applied* work (a red test, a break in another project), and silently
  reverting applied work would leave the model reasoning about a working tree
  that no longer matches what it was told. Correction after prompt feedback is
  the recovery-rate hypothesis; now it can actually be measured.
- **A clean bill is reported too.** Otherwise the model spends its next step
  calling `build` to learn what the harness already knows.
- **A climb where every rung skipped says nothing.** Not a C# file, no sandbox:
  silence is more honest than a hollow "verified", so no message is sent and no
  verification is recorded for the step.
- **Ladder outcomes feed the same metric counters as model-called builds and
  tests.** Recovery rate must not depend on who pressed the button, so
  `RunMetricsCollector.ObserveVerification` maps the compile rung onto the build
  counters and the test rungs onto the test counters. A post-write syntax
  failure counts as a broken state even though no build ran — the build it
  blocked would only have agreed. `create_file` now also counts as an edit;
  it was added after the collector and had been invisible to edits-to-green.
- **The critic's spend arrives pre-priced, and critic tokens stay out of the
  token counts.** `RunBudget.EstimatedCostUsd` adds
  `CritiqueResult.EstimatedCostUsd` as computed at the critic role's own
  prices, so `MaxCostUsd` can now trip on a hosted critic — the debt the old
  comment named. `MaxTotalTokens` still counts only worker tokens, because it
  guards the worker's context window, which the critic never occupies.
- **A single-file step gets the syntax rung on exactly what changed; a
  multi-file step starts at the compile rung**, which covers every file at
  once.
- **A harness failure to verify is logged and skipped, not reported to the
  model.** The harness failing to verify is not the model failing to code, and
  an error the model cannot act on is context spent making it stupider.
- **The change log is the trigger.** The loop watches its run's slice of
  `IChangeLog` for newly Applied entries rather than hardcoding which tools
  mutate, so a future mutating tool is verified the day it exists.

**Open**

- **Nothing forces a final green climb before `Completed`.** The model can
  still declare done with a red tree; the failure is visible in the change
  log's `VerificationSummary` and the metrics, but nothing gates completion on
  it. Whether it should is a policy question worth deciding against data from
  task 38 rather than instinct.
- **Rung 6 now runs inside the loop whenever critique is enabled**, which
  makes cost-per-solved-task with a hosted critic a real number nobody has
  measured. Task 38's job.
- The in-loop `RunFullSuite` switch is redundant until a `TestFilter` narrows
  rung 4 — with no filter, rung 4 already runs every test. Said in the options
  and the config comments; a smarter default filter is future work.
- The new settings (`VerifyAppliedChanges`, `TestFilter`) are in the dialog's
  Verification tab, and like every setting they apply on restart only.
- Task 37 (the critic transport and review persistence) is unchanged by this.

---

## 2026-07-24 — The second-opinion critic

**Shipped.** A critic role chosen per run rather than per process, a post-run
review of a finished run, and a retry only a human can press. Quorum handling so
an unreachable critic is no longer an approving vote. A `critic-remote` role
alongside `critic`, and a `RequiresApiKey` declaration so a control that offers a
critic can be greyed out instead of failing on press. A **Second opinion**
checkbox in the shell header and a review strip above the status bar. 252 tests
green, build clean. `docs/NewFeatures/claude-second-opinion.html` rewritten from
proposal to design note, with three corrections to what it previously claimed.

**Decided**

- **The critic is chosen before the run, not during it.** The first sketch was a
  three-state dropdown switchable mid-session. It was dropped because a run whose
  critic changed at change 7 of 20 is two arms, and no number taken from it
  belongs to either. Reading a checkbox when **Run** is pressed makes the run one
  arm by construction and costs nothing — the choice rides on `AgentRunRequest`
  next to the model role and the budget, and lands in the run record.
- **No critic ever starts a run.** The post-run reviewer composes a retry goal
  and stops; pressing the button is the human's job. An automatic retry would be
  a second attempt granted by a model, and a store that cannot tell a first
  attempt from a granted one reports `pass@2` under the name `pass@1`. Hence
  `Attempt` on the request, result, run record and `RunMetrics`.
- **Two critic roles, not one repointed role.** The roles dictionary was already
  open-ended; the only thing in the way was `CritiqueOptions.Role` being the
  single answer. `Role` is now the default and `RemoteRole` is what the checkbox
  asks for, with the role passed per call.
- **An unconfigured critic role is reported, never silently swapped for the
  default.** Falling back would answer a question the caller did not ask and put
  the wrong oracle in the transcript.
- **`RequiresApiKey` is declared, not inferred.** Guessing from the endpoint —
  `localhost` free, everything else paid — is wrong about reverse proxies, LAN
  servers and gateways alike.
- **An empty completion is a failure to judge, not an acceptance.** It joins the
  unreachable critics outside the quorum.
- **The `RunBudget` overload for billing a second role was written and then
  removed.** Nothing in a run bills a second role today, so it would have been
  untestable dead code. The real fix landed as `CritiqueResult.EstimatedCostUsd`,
  priced at the critic role and shown in the review; `RunBudget.EstimatedCostUsd`
  carries a comment naming the debt for whoever wires rung 6 into the loop.

**Corrected in the proposal document**

- It claimed `ICriticPanel.Enabled` "already models exactly this" for the
  no-API-key case. It did not: `ContainsRole` is a dictionary lookup, so a hosted
  critic with no key reported `Enabled == true` and the button would have failed
  on press — the exact thing that section said must not happen.
- It claimed a paid critic "slots into both without new plumbing", so a runaway
  critique loop "trips a budget rather than a credit card". `RunBudget` prices a
  whole run from one role's rates, so it does not.
- Its A/B framing (rung 6 versus a button on the approval banner) was replaced by
  during-the-run versus after-the-run, because the banner button was not what got
  built and the post-run review is not a variant of it.

**Open**

- **Nothing calls `VerificationLadder.VerifyAsync`.** Rung 6 is written, tested,
  and now takes a critic role — and no code path in `src` climbs the ladder. The
  in-run half of the feature is a capability the harness has and never uses, and
  the recovery-rate argument cannot be run at all until it is wired. Bigger and
  less visible than the transport gap, because everything around it compiles.
- **The transport is still missing.** `ChatClientFactory` builds one shape of
  client, so `critic-remote` can address an OpenAI-compatible gateway or a second
  local model of a different family — not Anthropic's `/v1/messages`. The shipped
  config points at `localhost:8004` rather than pretending otherwise. A critic
  needs no tools and no streaming, so the client this wants is small.
- **The review text is not persisted.** `CriticRole` and `Attempt` reach the run
  record; the critique itself lives in the view model until dismissed. An opinion
  that shaped a decision and left no trace is the one thing on that surface you
  cannot reconstruct.
- Critique is still off by default, so all of this is dormant until
  `Critique:Enabled` is set.

---

## 2026-07-24 — Settings dialog and the connection check

**Shipped.** A settings dialog over every configuration section, reached from
**Settings…** in the shell header, saving to a per-user layer. API keys stored
separately under DPAPI. A four-step connection check per served role. A guide of
its own at `docs/settings.html`, and corrections to the six documents it touched.
Then an About box: the Kintsunai logo, the credit line, and the build facts a
bug report needs. 235 tests green, build clean.

**Decided**

- **The dialog binds the real options classes, not editable copies of them.** A
  second, hand-maintained model of the configuration drifts the moment somebody
  adds a property, and the UI then quietly stops being able to set it. The cost
  of this choice is that the reader has to deduplicate list settings: the binder
  *appends* to a list that already holds defaults, so a naive save-then-load
  doubles the denied globs on every visit.
- **Saved settings are inserted ahead of the environment-variable source, not
  appended.** Appending would have been shorter and would have let a preference
  saved once, on one machine, redefine what `config/phase1.json` means. The
  chain is: appsettings.json < saved settings < environment < command line <
  `--config` arm.
- **API keys are lifted out of the document by the store, not by its callers**,
  and the `ApiKey` property is *removed* rather than nulled, so the settings file
  carries no trace of a key having been there.
- **The check ends with a real completion.** A served alias whose weights failed
  to load answers `/models` perfectly well, so a check that stopped at a
  handshake would pass in exactly the case it most needs to fail — and would be
  believed. Four stages are reported separately because the four failures have
  four different fixes.
- **The probe uses the bare transport** — no constrained decoding, no telemetry
  stage. "Can this endpoint, key and alias produce a completion" is a different
  question from "does this server honour `guided_json`".
- Keys are tested against **what is on screen**, not what the harness started
  with, so a pasted key can be checked before it is saved.

**Open**

- **Settings apply on restart only.** Every section binds once at startup through
  `IOptions<T>`, so a save does not reach the running process; the dialog says so
  and offers *Save and restart*. Making it live would mean moving consumers
  across Core, Tools and Models to `IOptionsMonitor<T>` — a much larger change
  than the dialog itself, and not attempted.
- **`WORKPLAN.md` stops at task 35.** Nothing since — `create_file`, the guides,
  the proposals, this dialog — has an entry. Either backfill it or accept that
  this file is now the record of work after task 35.
- Off Windows the secret store degrades to base64 *encoding* and says so through
  the scheme name. Nobody has run the app there; it is the console host that
  would meet it first.
- **The About box credits Kintsunai; `Directory.Build.props` still says
  `<Company>GlassCoder</Company>`.** Two answers to the same question, and the
  assembly metadata is the one nobody looks at until it is wrong.

---

## 2026-07-23 — create_file, rung 2, the tutorials, and three proposals

**Shipped.** The `create_file` tool. A fix to the in-memory compile rung. The
desktop app guide and two tutorials. Three design notes under
`docs/NewFeatures`, and the operator's guide linking them.

**Decided**

- **Creation and modification stay separate verbs.** `edit_file` can only change
  what already exists, so a new file had no route into the workspace at all —
  suite-07 could only be passed by cramming a new type into an existing file,
  which meant the task was measuring the tool set rather than the model. An
  *upserting* create tool would have been a hole straight through the guarantee
  that "replace one exact, unique string" is the only way an existing file
  changes, so `create_file` refuses to overwrite and points at `edit_file`.
- **Rung 2 now synthesises the SDK's implicit global usings.** The in-memory
  compile never runs MSBuild, and the generated usings file lives under `obj/`,
  which the workspace deny list excludes from every access. Existing files got
  away with it because only *introduced* errors gate; new files did not, so a
  well-formed class calling `ArgumentNullException.ThrowIfNull` was refused
  before it reached disk. The harness was worst at exactly the task it should be
  best at.
- **The three proposals are marked not-implemented, prominently.** Design notes
  sitting one click from shipped reference documentation are otherwise
  mistakable for shipped features.
- When the two tutorials disagreed about three UI details, **the one reproduced
  from a live run was right** and the hand-written mockups were corrected.

**Open**

- **`CriticPanel` returns `Refuted=false` for a critic it could not reach**, so
  an unreachable critic is arithmetically indistinguishable from one that read
  the change and accepted it — and the summary reports it as having accepted.
  The comment above that line says the opposite is intended. Harmless while the
  critic is a local endpoint; routine once it is a hosted API. Recorded in
  `docs/NewFeatures/claude-second-opinion.html`; not fixed.
- The three proposals remain unimplemented and are not prerequisites for any
  phase. The harness-advisor note is explicitly falsifiable: backtest it against
  historical logs and abandon it if the two known findings are not recovered.
- No fixture in the task suite needs external knowledge, so the MCP-retrieval
  proposal cannot be shown to help until a task that does is written.

---

## 2026-07-22 — The harness, end to end

**Shipped.** Workplan tasks 1–35: solution layout, the shared bootstrap, the
model seam with constrained decoding, structured logging, the tool registry and
its guardrail, the controller loop, the verification ladder, metrics, the task
suite and ablation runner, the three WPF surfaces, the console host, and the
Phase 6 freshness work. Plus the operator's guide and the DGX Spark setup guide.

**Decided**

- **One bootstrap for both front ends.** `GlassCoderHost.CreateBuilder` is what
  the WPF app and the console host share; two front ends binding different
  configuration would slowly become two different agents, and no measurement
  taken in one would apply to the other.
- **The compactor is deterministic.** A model-written summary would cost a call
  inside the loop and silently contaminate ablation arms.
- **Suite fixtures live as text, not files**, so every arm starts
  byte-identical, and each oracle is an exit code — no test framework to restore,
  and it runs identically in a network-dropped container.
- **`InvariantGlobalization` was removed from `Directory.Build.props`.** It was
  added in task 2 as a startup optimisation and is harmless for the libraries and
  the console host, which format with `InvariantCulture` and compare with
  `Ordinal`. It is fatal for WPF: every `FrameworkElement` carries
  `xml:lang="en-us"`, and the binding engine resolves that through
  `XmlLanguage.GetSpecificCulture()` on the first data-bound element, so the app
  died inside `Window.Show()` before rendering anything. `ArchitectureTests` now
  fails if anyone reintroduces it.

**Open**

- Phases 2 through 6 are *built* but mostly *off*: critique, orchestration and
  the bash tool all ship disabled. Nothing has been measured with them on.
