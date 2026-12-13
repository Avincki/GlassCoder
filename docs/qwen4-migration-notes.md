# Qwen4 migration — handoff notes (2026-12-13)

Handoff from the cloud Claude Code session "Qwen4 model evaluation and setup"
(https://claude.ai/code/session_01JZDmVxu9MThMwGuCwBkiit) so a session on the Spark can pick it up.
Nothing below has been run on the Spark or the Beast yet. Throughput numbers and vLLM flags come from
community repos and blogs, not from Qwen's own pages (huggingface.co and the QwenLM GitHub were not
reachable from the cloud session). Verify them against the official model card before relying on them.

## Decision (Alex)

- Qwen3-Coder-Next on the Spark was not satisfying, so it is being removed.
- Qwen3.8-27B on the Beast is also being replaced.
- **Qwen4-35B-A3B goes on both devices.** The phi-4 critic on the Spark stays (it is a non-Qwen critic for a Qwen worker).
- Recommendation: remove the containers but **keep the old weights on disk** until Qwen4 has done a few real GlassCoder runs, so going back is one `docker run`.

## What exists (as of 13 Dec 2026)

| Model | Weights | Status |
|---|---|---|
| Qwen4-35B-A3B | Open, Apache 2.0, official BF16 + FP8 | Released 3–4 Dec 2026 |
| Qwen4-Max | API only | 16 Nov 2026 |
| Qwen4-27B / Flash / Plus | — | Named, no date |
| Qwen4 Coder | — | Not released or announced with a date |

Per community pages (unverified): MoE with 35B total / ~3B active parameters, a built-in MTP draft head, a 20.5 GB n-gram ("Engram") lookup table that is only read and can sit in GPU memory, RAM or SSD, 256K context (some say 1M), image input.

## Expected speed (single request, generation)

| Setup | tok/s | Source |
|---|---|---|
| Current worker, Qwen3-Coder-Next NVFP4 on the Spark | ~17 | `config/appsettings.json` comment |
| Qwen4 on the Spark, official FP8, vLLM + MTP=1 | ~40–43 (~100 total over 4 requests) | tonyd2wild/Qwen4-35B-A3B-DGX-Spark |
| Qwen4 on the Spark, community NVFP4, vLLM + MTP | 48–89 | tonyd2wild (48), LowKey88 (74 prose / 89 code) |
| Qwen4 on the RTX 5090, llama.cpp 4-bit | ~170–250 | several community posts |

Coding quality: there is no like-for-like number. Qwen3-Coder-Next has an official 70.6% SWE-bench Verified. Qwen4-35B-A3B's card reportedly gives DeepSWE 61.8 instead (against 42.2 for Qwen3.8-27B). Measure it with `glasscoder ablate`.

## Spark: swap the worker (UNVERIFIED flags)

Removing the coder frees its 0.65 share. Qwen4 at 0.62 plus the critic at 0.18 = 0.80, which keeps the desktop headroom.

```bash
docker rm -f vllm-qwen        # weights stay in ~/.cache/huggingface

docker run -d --name vllm-qwen4 --restart unless-stopped \
  --gpus all --ipc=host -p 8002:8000 \
  -v ~/.cache/huggingface:/root/.cache/huggingface \
  vllm/vllm-openai:qwen4 \
  Qwen/Qwen4-35B-A3B-FP8 \
  --served-model-name worker \
  --max-model-len 262144 \
  --gpu-memory-utilization 0.62 \
  --max-num-seqs 4 \
  --kv-cache-dtype fp8 \
  --engram-config '{"disk_offload":true}' \
  --speculative-config '{"method":"mtp","num_speculative_tokens":1}' \
  --enable-auto-tool-choice --tool-call-parser qwen4 --reasoning-parser qwen4 \
  --enable-prefix-caching
```

Check before relying on it:
- **Image tag:** tonyd2wild used `vllm/vllm-openai:qwen4`; LowKey88 used `qwen4-arm64-cu132` (a dev build, `0.1.dev26393+gf247de72b`). Prefer a numbered vLLM release if Qwen4 support has landed in one.
- **Flags:** `--engram-config` and the speculative config come from a summary of the tonyd2wild README, which also sets `"index_share_for_mtp_iteration": true`. Compare with that README.
- **Memory:** one repo reports the GB10 hard-froze twice at 0.75 with the lookup table held in memory. Keep 0.62–0.68 and the table on SSD (reported cost ~1.5% speed).
- **NVFP4:** `--kv-cache-dtype nvfp4` fails on the GB10, so use an FP8 cache. Try NVFP4 weights only after FP8 works; there are almost no accuracy checks on them.
- **Health checks:** follow section 07 of `docs/dgx-spark-install-worker-critic.html`.

## Beast (RTX 5090, 32 GB): replace Qwen3.8

- FP8 (~35 GB) does not fit, so use NVFP4 (~25 GiB) or a GGUF. Take the exact NVFP4 repo id (HisyamN or RadixArk) from the LowKey88 or tonyd2wild README.
- The 20.5 GB lookup table has to go to system RAM or SSD.
- Start at `--gpu-memory-utilization 0.92 --max-model-len 65536`, with the same parser, MTP and FP8-cache flags as the Spark, then raise the context.
- The Beast is x86, so it needs the x86 build of the Qwen4 image.
- No confirmed vLLM-on-5090 recipe was found. llama.cpp is the proven fallback, but GlassCoder's constrained decoding (`guided_json`) is vLLM-specific.

## GlassCoder implications

- With the alias `worker` on `:8002`, endpoints do not change. The model id is read from `/v1/models` `data[].root`, so runs record the new checkpoint.
- **Thinking off:** `Reasoning.Level = Off` sends `chat_template_kwargs {"enable_thinking": false}`. It is unconfirmed whether Qwen4 honours it. Check it with the Reasoning rung of the role Test. If not, use `reasoning_effort: "none"`.
- **`Medium` breaks:** one repo reports `reasoning_effort: "medium"` returns HTTP 400 on Qwen4 (accepted: `none / low / high / xhigh`). Avoid `Medium`, including in the `--arms reasoning` ablation.

## Open questions for Alex

1. Does the Beast run vLLM in native Linux or WSL, and how much system RAM does it have (for the 20.5 GB table)?
2. Should both boxes serve under the same alias `worker`, or should the Beast get its own role (e.g. `worker-fast`)?
3. Should we write an as-built Qwen4 guide next to `docs/dgx-spark-install-worker-critic.html` and update `config/appsettings.json`?

## Sources

- https://github.com/LowKey88/Qwen4-35B-A3B-NVFP4-DGX-Spark (read in full)
- https://github.com/tonyd2wild/Qwen4-35B-A3B-DGX-Spark (read; partly summarised)
- https://github.com/prestonlogan/Qwen4-35B-Single-DGX-Spark
- https://gpuwerk.com/blog/qwen4-35b-a3b-dgx-spark/
- https://www.orcarouter.ai/blog/qwen4-35b-a3b-dgx-spark-fp8
- https://llmcheck.net/blog/qwen-4-coder-review/
- https://enjoy.dev/blog/qwen4-35b-a3b/
- https://huggingface.co/blog/Abdelkareem/qwen4-35b-a3b-at-the-silicon-limit-32-gb-rtx-5090
- https://windowsforum.com/news/qwen4-35b-a3b-hits-512-tokens-s-on-rtx-5090-benchmarks-and-windows-setup.455341/
- https://raw.githubusercontent.com/QwenLM/Qwen3-Coder/main/qwen3_coder_next_tech_report.pdf
- https://www.devolute.org/en/insights/open-source/qwen4-35b-local-coding-mac

Only the two GitHub repos marked "read" were opened; the rest are cited from search summaries.
