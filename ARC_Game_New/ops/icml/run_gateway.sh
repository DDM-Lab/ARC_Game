#!/bin/bash
# ICML benchmark: one frontier model through the CMU AI gateway, canonical config, from any machine
# that can reach https://ai-gateway.andrew.cmu.edu (no GPU).
#
#   ARC_API_KEY=... ops/icml/run_gateway.sh <model> <effort> [workers] [extra bench flags...]
#   e.g. ops/icml/run_gateway.sh us.anthropic.claude-haiku-5-5 low 4
#
# Same flags as the local arms (ops/benchmark_cluster.sbatch): minimal_v8, compact obs, history 1,
# task_only transfers, 1 tool round, sim + study rules, the 119 human seeds; max_tokens 16000 (= the
# thinking-on local arms; these models think at <effort>). The gateway goes in --base-url so
# reasoning_effort is forwarded. Output: $RUNS/<model>_eff-<effort>/episodes.jsonl (RESUME-safe).
M=$1; E=$2; W=${3:-4}
H=$(cd "$(dirname "$0")/../.." && pwd)                  # ARC_Game_New
RUNS=${RUNS:-$H/benchmark_results/icml_gateway}
OUT=$RUNS/$(echo "$M" | tr '/:' '__')_eff-$E
S=${SEEDS:-$H/bench/seeds/human_c0_c1.txt}
: "${ARC_API_KEY:?set ARC_API_KEY to your CMU AI gateway key}"
mkdir -p "$OUT"; cd "$H" || exit 1
export CORA_STUDY_RULES=1
exec ${PY:-python} -u -m bench --models "$M" \
  --base-url https://ai-gateway.andrew.cmu.edu/v1 --reasoning_effort "$E" --max_tokens "${MAX_TOKENS:-16000}" --tool-rounds 1 \
  --obs_encoding compact --prompt "${PROMPT:-minimal_v8}" --image_mode none --transfers task_only --history 1 \
  --env sim --seeds "$S" --resume --episodes $(wc -l < "$S") --rounds 40 --workers "$W" --out "$OUT" "${@:4}"
