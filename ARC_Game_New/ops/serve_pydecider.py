"""Serve a decision model that ships only a Python API on POST /v1/systemone (the shape bench.decision
speaks), like ops/serve_clef.py does for Clef.

    --kind pplx   Perplexity Decider (perplexity-ai/pplx-decider-*): checkpoint/source/src/pplx_decider,
                  Decider.from_pretrained(ckpt).decide(request) -> SystemOne response
    --kind pplx2  the same over two GPUs, for pplx-decider-v1.2 (27B, 52 GiB; Auton GPUs are 48 GB): the
                  Qwen3.5 backbone is loaded with device_map="auto" across cuda:0/cuda:1 (accelerate), its
                  output moved back to cuda:0 where the readout head sits. Reference path (fast=False) only.
    --kind hf     a transformers remote-code model with .decide(state, questions) (vllm-sr/mobius-1-flash)

GLiDE (python -m glide.server) and IVE (python -m decision_model.server) ship their own SystemOne
servers; ops/benchmark_decision.sbatch starts those directly.

    python ops/serve_pydecider.py /path/to/pplx-decider-flash-v1.2 --kind pplx --port 8810
"""
from __future__ import annotations

import argparse
import json
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


def load(kind, ckpt):
    if kind == "pplx":
        sys.path.insert(0, f"{ckpt}/source/src")
        from pplx_decider import Decider
        model = Decider.from_pretrained(ckpt, device="cuda")
        return lambda req: model.decide(req)
    if kind == "pplx2":
        import torch
        sys.path.insert(0, f"{ckpt}/source/src")
        import pplx_decider.model as PM
        orig = PM.Qwen3_5Model.from_pretrained

        def split_from_pretrained(path, **kw):
            m = orig(path, device_map="auto", max_memory={0: "30GiB", 1: "44GiB"}, **kw)
            for mod in m.modules():          # fla/triton kernels launch on the current device
                ps = next(mod.parameters(recurse=False), None)
                if ps is not None and ps.is_cuda:
                    mod.register_forward_pre_hook(lambda _m, _a, d=ps.device: torch.cuda.set_device(d))
            def back_to_0(_m, _a, out):
                out.last_hidden_state = out.last_hidden_state.to("cuda:0")
                torch.cuda.set_device(0)
                return out
            m.register_forward_hook(back_to_0)
            m.to = lambda *a, **k: m             # Decider.__init__ calls .to(cuda) on it; keep the split
            print(f"[serve_pydecider] pplx2 device map: {sorted(set(map(str, m.hf_device_map.values())))}", flush=True)
            return m

        PM.Qwen3_5Model.from_pretrained = split_from_pretrained
        model = PM.Decider.from_pretrained(ckpt, device="cuda:0")
        return lambda req: model.decide(req)
    if kind == "hf":
        import torch
        from transformers import AutoModel
        model = AutoModel.from_pretrained(ckpt, trust_remote_code=True, device_map="cuda", dtype=torch.bfloat16)
        return lambda req: model.decide(req["state"], req["questions"])
    raise ValueError(f"unknown --kind {kind!r}")


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("checkpoint")
    ap.add_argument("--kind", required=True, choices=["pplx", "pplx2", "hf"])
    ap.add_argument("--port", type=int, default=8810)
    ap.add_argument("--name", default="decider")
    a = ap.parse_args(argv)

    t = time.time()
    decide = load(a.kind, a.checkpoint)
    print(f"[serve_pydecider] loaded {a.checkpoint} ({a.kind}) in {time.time() - t:.0f}s", flush=True)
    lock = threading.Lock()                     # one GPU, one forward pass at a time
    stats = {"requests": 0, "seconds": 0.0}

    class Handler(BaseHTTPRequestHandler):
        def _send(self, code, obj):
            body = json.dumps(obj).encode()
            self.send_response(code)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            if self.path.rstrip("/") == "/health":
                return self._send(200, {"status": "ok", "model": a.name, **stats})
            self._send(404, {"error": "not found"})

        def do_POST(self):
            if self.path.rstrip("/") != "/v1/systemone":
                return self._send(404, {"error": "not found"})
            try:
                req = json.loads(self.rfile.read(int(self.headers.get("Content-Length") or 0)))
                req.pop("model", None)
                t0 = time.time()
                with lock:
                    resp = decide(req)
                dt = time.time() - t0
                stats["requests"] += 1; stats["seconds"] += dt
                resp["model"] = a.name
                resp.setdefault("usage", {})["latency_s"] = round(dt, 4)
                self._send(200, resp)
            except Exception as e:                  # a bad request must not kill the server
                self._send(400, {"error": f"{type(e).__name__}: {e}"})

        def log_message(self, *args):
            pass

    print(f"[serve_pydecider] listening on :{a.port}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", a.port), Handler).serve_forever()


if __name__ == "__main__":
    main()
