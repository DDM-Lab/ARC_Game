#!/bin/bash
# ICML benchmark: one local open-weight model (vLLM on Auton) on the canonical config.
#
#   ops/icml/submit_llm.sh <tag> <hf model id> <HF_HOME> <tp> <think 0|1> [extra sbatch args]
#   e.g. ops/icml/submit_llm.sh q35_4b Qwen/Qwen3.5-4B $CORA_ROOT/.cache/huggingface 1 0
#
# Canonical config: v8 prompt (minimal_v8), ENV=sim, CORA_STUDY_RULES=1 (waste counted by default),
# the 119 human seeds (bench/seeds/human_c0_c1.txt), 40 rounds, RESUME (a resubmit replays errored/missing
# games). Output: $CORA_ROOT/icml/llm/<tag>_<suffix>/episodes.jsonl. See docs/icml/RUNBOOK.md.
#
# Arms (env vars; each adds a folder suffix):
#   HISTORY=K          K turns of conversation replayed (_hK; 65k context, HIST_LEN overrides)
#   KEEP_REASONING=1   thinking on + HISTORY>1: earlier turns keep their reasoning (_keep)
#   PROMPT=<pack>      e.g. tutorial_text_v2, tools_only_v1 (_<pack>)
#   BRIEFING_IMAGES=<dir>  tutorial screens pinned after the system prompt (prompts/tutorial_pages_v1)
C=${CORA_ROOT:-/zfsauton/scratch/$USER/CORA}
CODE=${CODE:-$C/code_icml}             # a copy of this repo's ARC_Game_New (rsync it there)
tag=$1; model=$2; hf=$3; tp=$4; think=$5; shift 5
cd "$CODE" || exit 1
export CORA_STUDY_RULES=1 ARC_GAME_PATH=$CODE MODE=local ENV=sim PROMPT=${PROMPT:-minimal_v8} \
       SEEDS=${SEEDS:-$CODE/bench/seeds/human_c0_c1.txt} RESUME=1 \
       ROUNDS=40 MODEL=$model HF_HOME=$hf TP=$tp WORKERS=${WORKERS:-16}
case "$model" in *Qwen3.[5-9]*) export VLLM_EXTRA='--enable-prefix-caching --mamba-cache-mode align' ;; *) export VLLM_EXTRA='--enable-prefix-caching' ;; esac
if [ "$think" = 1 ]; then export NOTHINK=0 MAX_MODEL_LEN=32768 MAX_TOKENS=16000 STALL_MIN=120; sfx=think; else export NOTHINK=1 MAX_MODEL_LEN=16384; sfx=nothink; fi
if [ "${HISTORY:-1}" != 1 ]; then sfx=${sfx}_h$HISTORY; export MAX_MODEL_LEN=${HIST_LEN:-65536}; fi
# stock Qwen3.5 drops earlier turns' reasoning; the keep-thinking template keeps it
if [ "${KEEP_REASONING:-0}" = 1 ]; then sfx=${sfx}_keep; export VLLM_EXTRA="$VLLM_EXTRA --chat-template $CODE/ops/chat_templates/qwen35_keepthink.jinja"; fi
if [ "$PROMPT" != minimal_v8 ]; then sfx=${sfx}_$PROMPT; fi
# 49 pinned screens (~24k tokens) need a longer context and a per-prompt image limit
if [ -n "${BRIEFING_IMAGES:-}" ]; then export MAX_MODEL_LEN=${IMG_LEN:-98304}; export VLLM_EXTRA="$VLLM_EXTRA --limit-mm-per-prompt {\"image\":64}"; fi
export OUT=$C/icml/llm/${tag}_$sfx
mkdir -p "$OUT"
sbatch --parsable -J icml_${tag}_$sfx --qos=qos_general --gres=gpu:a6000:$tp -c 16 --mem 96G --time=2-00:00:00 "$@" ops/benchmark_cluster.sbatch
