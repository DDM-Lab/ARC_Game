#!/bin/bash
# Benchmark one decision model (bench --policy decision) on the cluster: serve it on this node,
# play the sweep's seeds through the Linux build, and compare with the sweep's LLM and baseline arms.
#
#   MODEL_NAME=clef-flash CKPT=/zfsauton/scratch/$USER/models/decision/Cloudflare__clef-flash \
#     sbatch ops/benchmark_decision.sbatch
#   BACKEND=tdecision needs MODEL_NAME=T-Decision-1 (the adapter rejects requests naming any other model, HTTP 422)
#   BACKEND=jev MODEL_NAME=jev-9b CKPT=/zfsauton/scratch/$USER/models/decision/autotrust__JEV-9B \
#     sbatch ops/benchmark_decision.sbatch      # vLLM + ops/serve_jev.py
#
# Defaults match the LLM arms of the 1.0.2 sweep (seeds 7000.., prompt minimal_v7), and every
# turn's record keeps each question's options and full answer probabilities (rounds[i].raw).
#
#SBATCH --job-name=cora_decision
#SBATCH --partition=general
#SBATCH --qos=qos_general
#SBATCH --gres=gpu:a6000:1
#SBATCH --cpus-per-task=16
#SBATCH --mem=64G
#SBATCH --time=4:00:00
#SBATCH --output=/zfsauton/scratch/%u/CORA/logs/bench/%x_%j.out
set -uo pipefail
ARC=${ARC_GAME_PATH:-/zfsauton/scratch/$USER/ARC_Game_ddm/ARC_Game_New}
cd "$ARC"
export ARC_GAME_PATH="$ARC" PYTHONUNBUFFERED=1 HF_HUB_OFFLINE=1
PY=${PY:-/zfsauton/scratch/$USER/conda_envs/vllm027/bin/python}
# The model server needs accelerate; the qwen35 env has it, with the torch (2.11) Clef was tested on.
SERVER_PY=${SERVER_PY:-/zfsauton/scratch/$USER/conda_envs/qwen35/bin/python}
# glide / ive / pplx backends: the env with those models' pinned torch 2.14 + transformers 5.17 (+ fla 0.5.2)
DM_PY=${DM_PY:-/zfsauton/scratch/$USER/conda_envs/glide/bin/python}
# torchvision 0.29 (needed by IVE / Perplexity / MOBIUS processors) lives beside that env, not in it
export DM_PYTHONPATH=${DM_PYTHONPATH:-/zfsauton/scratch/$USER/pylibs/tv029}
MODEL_NAME=${MODEL_NAME:-clef-flash}
CKPT=${CKPT:-/zfsauton/scratch/$USER/models/decision/Cloudflare__clef-flash}
# SEEDS: a seed list (file or "a,b,c"; overrides SEED/EPISODES, as in benchmark_cluster.sbatch). RESUME=1 keeps finished games.
EPISODES=${EPISODES:-32}; SEED=${SEED:-7000}; WORKERS=${WORKERS:-8}; PROMPT=${PROMPT:-}   # empty: cora.prompts.DEFAULT_PACK (minimal_v7)
ENV=${ENV:-unity}                  # sim: play the surrogate (no Unity build needed)
SCHEMA=${SCHEMA:-v1}               # v2: one build question per free site (bench --decision-schema)
BACKEND=${BACKEND:-clef}           # clef: ops/serve_clef.py | glide | glide2 | pplx2 | ive | pplx | hf | tdecision | jev: vLLM + ops/serve_jev.py | jev-hf: serve_jev.py --backend hf | llm: vLLM + ops/serve_llm_decision.py
BP=$(( 20000 + (${SLURM_JOB_ID:-0} % 180) * 64 ))
# Job ids that agree mod 180 got the same ports, and two such jobs on one node collided (Dec 30:
# a decision job's health check answered by another job's vLLM). Step to the next 64-port block
# until this job's server ports (BP+900, BP+901) are free on this node.
_port_free() { ! (exec 3<>/dev/tcp/127.0.0.1/$1) 2>/dev/null; }
for _i in $(seq 0 179); do
  _p=$(( BP + 900 )); { _port_free $_p && _port_free $((_p + 1)); } && break
  BP=$(( 20000 + ((${SLURM_JOB_ID:-0} + _i + 1) % 180) * 64 ))
done
PORT=$((BP + 900))
OUT=${OUT:-benchmark_results/decision_${MODEL_NAME}_${SLURM_JOB_ID:-local}}
mkdir -p "$OUT"
echo "=== $MODEL_NAME  job=${SLURM_JOB_ID:-local} node=$(hostname) $(git log --oneline -1) $(date)"
if [ "$BACKEND" = jev ]; then
  VPORT=$((BP + 901))
  $PY -m vllm.entrypoints.openai.api_server --model "$CKPT" --served-model-name "$MODEL_NAME" \
      --enable-lora --max-lora-rank 32 --lora-modules jev-decision="$CKPT/adapter_vllm" \
      --logprobs-mode processed_logprobs --max-model-len ${MAX_LEN:-16384} \
      --enable-prefix-caching --mamba-cache-mode align --port $VPORT > "$OUT/vllm.log" 2>&1 &
  VLLM=$!
  for i in $(seq 1 90); do
    curl -sf "http://127.0.0.1:$VPORT/health" >/dev/null && { echo "    vllm ready after ${i}0s"; break; }
    kill -0 $VLLM 2>/dev/null || { echo "FATAL: vllm died"; tail -30 "$OUT/vllm.log"; exit 1; }
    sleep 10
  done
  $PY ops/serve_jev.py "$CKPT" --vllm "http://127.0.0.1:$VPORT" --port $PORT --name "$MODEL_NAME" > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = llm ]; then         # any chat LLM answering the typed questions (ops/serve_llm_decision.py)
  VPORT=$((BP + 901))                  # CKPT = the model id or path; 27B needs TP=2 and --gres=gpu:a6000:2
  export VLLM_USE_FLASHINFER_SAMPLER=0 VLLM_WORKER_MULTIPROC_METHOD=spawn
  $PY -m vllm.entrypoints.openai.api_server --model "$CKPT" --served-model-name "$CKPT" \
      --tensor-parallel-size ${TP:-1} --attention-backend TRITON_ATTN --gpu-memory-utilization 0.85 \
      --logprobs-mode processed_logprobs --max-logprobs 32 --max-model-len ${MAX_LEN:-16384} \
      --enable-prefix-caching --mamba-cache-mode align --port $VPORT > "$OUT/vllm.log" 2>&1 &
  VLLM=$!
  for i in $(seq 1 120); do
    curl -sf "http://127.0.0.1:$VPORT/health" >/dev/null && { echo "    vllm ready after ${i}0s"; break; }
    kill -0 $VLLM 2>/dev/null || { echo "FATAL: vllm died"; tail -30 "$OUT/vllm.log"; exit 1; }
    sleep 10
  done
  $PY ops/serve_llm_decision.py "$CKPT" --vllm "http://127.0.0.1:$VPORT" --port $PORT --name "$MODEL_NAME" \
      --state ${STATE_FORMAT:-compact} > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = glide ]; then        # Fastino GLiDE: its own SystemOne server (package `glide` in the checkpoint)
  VLLM=
  GLIDE_MODEL_NAME="$MODEL_NAME" PYTHONPATH="$CKPT:$DM_PYTHONPATH" $DM_PY -m glide.server --model "$CKPT" --port $PORT > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = glide2 ]; then       # GLiDE-27B over 2 GPUs (ops/glide_split.py; sbatch --gres=gpu:a6000:2)
  VLLM=
  GLIDE_MODEL_NAME="$MODEL_NAME" PYTHONPATH="$CKPT:$DM_PYTHONPATH" $DM_PY ops/glide_split.py --model "$CKPT" --port $PORT > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = pplx2 ]; then        # Perplexity Decider 27B over 2 GPUs (sbatch --gres=gpu:a6000:2)
  VLLM=
  PYTHONPATH="$DM_PYTHONPATH" $DM_PY ops/serve_pydecider.py "$CKPT" --kind pplx2 --port $PORT --name "$MODEL_NAME" > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = ive ]; then          # Illuin IVE: its own SystemOne server (checkpoint/source/src/decision_model)
  VLLM=
  PYTHONPATH="$CKPT/source/src:$DM_PYTHONPATH" $DM_PY -m decision_model.server --model "$CKPT" --port $PORT > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = pplx ]; then         # Perplexity Decider: Python API wrapped by ops/serve_pydecider.py
  VLLM=
  PYTHONPATH="$DM_PYTHONPATH" $DM_PY ops/serve_pydecider.py "$CKPT" --kind pplx --port $PORT --name "$MODEL_NAME" > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = hf ]; then           # remote-code model with .decide() (MOBIUS-1 Flash), via ops/serve_pydecider.py
  VLLM=
  PYTHONPATH="$DM_PYTHONPATH" $DM_PY ops/serve_pydecider.py "$CKPT" --kind hf --port $PORT --name "$MODEL_NAME" > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = tdecision ]; then    # T-Tech T-Decision: vLLM (their flags) + their SystemOne adapter (src/tdecision_adapter.py)
  VPORT=$((BP + 901))                  # README tested vLLM 0.34; this is vllm027
  # No CUDA toolkit on Auton nodes: FlashInfer's JIT sampler cannot build (as in the llm backend)
  export VLLM_USE_FLASHINFER_SAMPLER=0 VLLM_WORKER_MULTIPROC_METHOD=spawn
  # FLASH_ATTN: T-Decision's layers take vLLM's encoder-attention path, whose Triton kernel needs 160 KB of
  # shared memory (A6000 has 99 KB): EngineDeadError OutOfResources on the first request.
  $PY -m vllm.entrypoints.openai.api_server --model "$CKPT" --served-model-name T-Decision-1 --dtype bfloat16 \
      --attention-backend ${TDEC_ATTN:-FLASH_ATTN} \
      --max-model-len ${MAX_LEN:-32768} --max-num-batched-tokens 49152 --no-enable-prefix-caching \
      --no-enable-chunked-prefill --enforce-eager --logprobs-mode raw_logprobs --port $VPORT > "$OUT/vllm.log" 2>&1 &
  VLLM=$!
  for i in $(seq 1 90); do
    curl -sf "http://127.0.0.1:$VPORT/health" >/dev/null && { echo "    vllm ready after ${i}0s"; break; }
    kill -0 $VLLM 2>/dev/null || { echo "FATAL: vllm died"; tail -30 "$OUT/vllm.log"; exit 1; }
    sleep 10
  done
  $PY "$CKPT/src/tdecision_adapter.py" --backend vllm --url "http://127.0.0.1:$VPORT" --model-path "$CKPT" \
      --port $PORT > "$OUT/server.log" 2>&1 &
elif [ "$BACKEND" = jev-hf ]; then       # JEV in-process (transformers + peft): no vLLM needed
  VLLM=
  $SERVER_PY ops/serve_jev.py "$CKPT" --backend hf --port $PORT --name "$MODEL_NAME" > "$OUT/server.log" 2>&1 &
else
  VLLM=
  $SERVER_PY ops/serve_clef.py "$CKPT" --port $PORT --name "$MODEL_NAME" ${CLEF_ARGS:-} > "$OUT/server.log" 2>&1 &
fi
SRV=$!
trap 'kill $SRV $VLLM 2>/dev/null' EXIT
for i in $(seq 1 90); do
  # a server without /health (T-Decision's adapter) is up once an empty POST is refused with a 4xx
  { curl -sf "http://127.0.0.1:$PORT/health" >/dev/null || [[ $(curl -s -o /dev/null -w "%{http_code}" -X POST \
      -H "Content-Type: application/json" -d "{}" "http://127.0.0.1:$PORT/v1/systemone") == 4* ]]; } \
      && { echo "    server ready after ${i}0s"; break; }
  kill -0 $SRV 2>/dev/null || { echo "FATAL: server died"; tail -30 "$OUT/server.log"; exit 1; }
  sleep 10
done
$PY -u -m bench --policy decision --models "$MODEL_NAME" --base-url "http://127.0.0.1:$PORT" \
    --episodes "$EPISODES" --workers "$WORKERS" --seed "$SEED" --rounds 40 --base-port $BP --out "$OUT" \
    --obs_encoding compact ${PROMPT:+--prompt "$PROMPT"} --env "$ENV" --decision-schema "$SCHEMA" \
    ${SEEDS:+--seeds "$SEEDS"} ${RESUME:+--resume} \
    > "$OUT/bench.log" 2>&1
echo "    bench exit=$?  server: $(curl -s http://127.0.0.1:$PORT/health)"
grep -E "Error|error" "$OUT/bench.log" | head -5
$PY - "$OUT" "${COMPARE:-}" <<'PYEOF'
import collections, glob, json, os, statistics as st, sys
def arm(paths):
    eps = [json.loads(l) for p in paths for l in open(p) if l.strip()]
    eps = [e for e in eps if e.get("rounds")]
    if not eps: return None
    sc = [e["rounds"][-1]["comps"]["score"] for e in eps]; n = len(eps)
    calls = collections.Counter(c["status"] for e in eps for r in e["rounds"] for c in r.get("calls", []))
    empty = sum(1 for e in eps for r in e["rounds"] if not r.get("calls")) / sum(len(e["rounds"]) for e in eps)
    return (n, sum(len(e["rounds"]) == 29 for e in eps), st.mean(sc), st.pstdev(sc), st.mean(e["rounds"][-1]["budget"] for e in eps),
            calls["executed"] / n, calls["refused"] / n, calls["invalid"] / n, empty)
rows = {os.path.basename(sys.argv[1].rstrip("/")): arm(glob.glob(sys.argv[1] + "/**/episodes.jsonl", recursive=True))}
if sys.argv[2]:
    for d in sorted(os.listdir(sys.argv[2])):
        r = arm(glob.glob(os.path.join(sys.argv[2], d, "**", "episodes.jsonl"), recursive=True))
        if r: rows[d] = r
print(f"{'arm':30s} {'n':>3s} {'full':>4s} {'score':>7s} {'sd':>6s} {'budget':>12s} {'exec/g':>7s} {'refu/g':>7s} {'inval/g':>7s} {'empty':>6s}")
for d, r in sorted(rows.items(), key=lambda kv: -(kv[1][2] if kv[1] else -9)):
    if r: print(f"{d:30s} {r[0]:3d} {r[1]:4d} {r[2]:7.4f} {r[3]:6.4f} {r[4]:12,.0f} {r[5]:7.1f} {r[6]:7.1f} {r[7]:7.1f} {r[8]:6.1%}")
PYEOF
echo "=== done $(date)"
