"""Serve Fastino GLiDE across two GPUs: python ops/glide_split.py --model CKPT --port P (same args as glide.server).

GLiDE-27B needs one >=80 GB GPU as shipped (52 GB weights; Glide.from_pretrained loads everything on one device and
GLiDE is not a vLLM architecture: a Qwen3.5 backbone with a looped middle and its own readout head). Auton has 48 GB
A6000s, so this replaces Glide.from_pretrained with the same loader placing decoder layers [0, n/2) plus the embeddings
on cuda:0 and layers [n/2, n) plus the final norm and readout on cuda:1 (a pipeline split, no tensor parallelism), with
forward pre-hooks that move each module's inputs to its device. Text only (vision=False), which bench.decision is.
Then glide.server runs unchanged on top. Requires the checkpoint dir on PYTHONPATH (package `glide`).
"""
from __future__ import annotations

import json
import os
import runpy
import sys
import time

import torch


def _to(x, dev):
    if torch.is_tensor(x):
        return x.to(dev, non_blocking=True)
    if isinstance(x, tuple):
        return tuple(_to(v, dev) for v in x)
    if isinstance(x, list):
        return [_to(v, dev) for v in x]
    if isinstance(x, dict):
        return {k: _to(v, dev) for k, v in x.items()}
    return x


def _mover(dev):
    def hook(module, args, kwargs):
        torch.cuda.set_device(dev)            # fla / triton kernels launch on the current device
        return _to(args, dev), _to(kwargs, dev)
    return hook


def install():
    import glide.model as GM

    def from_pretrained(cls, path, device="cuda", dtype=None, vision=True, max_len=GM.DEFAULT_MAX_LEN,
                        token_budget=GM.DEFAULT_TOKEN_BUDGET, name=GM.DEFAULT_NAME, revision=None, token=None):
        from safetensors.torch import load_file
        from transformers import AutoConfig, AutoTokenizer
        t0 = time.time()
        torch.backends.cuda.enable_cudnn_sdp(False)
        dtype = dtype or torch.bfloat16
        with open(os.path.join(path, GM.DECISION_CONFIG)) as f:
            config = json.load(f)
        tokenizer = AutoTokenizer.from_pretrained(path)
        GM._check_codes(tokenizer, config)
        full = AutoConfig.from_pretrained(path)
        text_config = getattr(full, "text_config", full)
        text_config._attn_implementation = "sdpa"
        text_config.use_cache = False
        reader = GM._WeightReader(path)
        with torch.device("meta"):
            net = GM._Network(text_config, None, config.get("midloop")).to(dtype)
        n = text_config.num_hidden_layers
        split = n // 2
        d0, d1 = torch.device("cuda:0"), torch.device("cuda:1")

        def dev_for(mod_name):
            if mod_name.startswith("backbone.layers."):
                return d1 if int(mod_name.split(".")[2]) >= split else d0
            if mod_name.startswith("backbone.norm") or mod_name.startswith("readout"):
                return d1
            return d0

        for mod_name, mod in net.named_modules():     # materialize each tensor on its own device
            dev = dev_for(mod_name)
            for k, p in list(mod._parameters.items()):
                if p is not None:
                    mod._parameters[k] = torch.nn.Parameter(torch.empty(p.shape, dtype=p.dtype, device=dev),
                                                            requires_grad=False)
            for k, b in list(mod._buffers.items()):
                if b is not None:
                    mod._buffers[k] = torch.empty(b.shape, dtype=b.dtype, device=dev)
        missing = []
        with torch.no_grad():
            for pn, p in net.backbone.named_parameters():
                k = GM.LM_PREFIX + pn
                if not reader.has(k):
                    missing.append(k)
                    continue
                p.copy_(reader.get(k).to(device=p.device, dtype=dtype))
            w = net.readout.weight
            w.copy_(load_file(os.path.join(path, GM.READOUT_FILE))["weight"].to(device=w.device, dtype=dtype))
        if missing:
            raise RuntimeError(f"missing weights: {missing[:5]} ({len(missing)} total)")
        GM._restore_rotary(net, d0)                   # rotary embeddings live with the embeddings on cuda:0
        for i, layer in enumerate(net.backbone.layers[:n]):
            layer.register_forward_pre_hook(_mover(d1 if i >= split else d0), with_kwargs=True)
        net.backbone.norm.register_forward_pre_hook(_mover(d1), with_kwargs=True)
        net.readout.register_forward_pre_hook(_mover(d1), with_kwargs=True)
        net.eval().requires_grad_(False)
        print(f"[glide_split] loaded {path} in {time.time() - t0:.0f}s: layers 0-{split - 1} cuda:0, "
              f"{split}-{n - 1} cuda:1", flush=True)
        torch.cuda.set_device(d0)
        return cls(net, tokenizer, config, device="cuda:0", max_len=max_len, token_budget=token_budget, name=name)

    GM.Glide.from_pretrained = classmethod(from_pretrained)

    # GLiDE-27B's recurrent depth blends a block's input with its output (recurrent._lerp); when the block
    # spans the GPU split the two sit on different devices, so bring the output to the input's device.
    try:
        import glide.recurrent as GR
        _lerp = GR._lerp
        GR._lerp = lambda h, y, g: _lerp(h, y.to(h.device), g)
    except ImportError:
        pass


if __name__ == "__main__":
    install()
    sys.argv = ["glide.server"] + sys.argv[1:]
    runpy.run_module("glide.server", run_name="__main__")
