"""The brain server. The Unity game connects to it over a local WebSocket.

    python server.py            # then press Play in Unity

Messages (JSON), all on ws://127.0.0.1:8765/ws:
  Unity -> {"t":"hello","fighter":"fighter_1","features":51,"actions":11}
  server -> {"t":"info","trained":true,"samples":1541,"val_acc":0.67,"msg":"..."}

  Unity -> {"t":"act","id":12,"s":[51 numbers]}        (about 10 times a second)
  server -> {"t":"act","id":12,"p":[11 probabilities]}  (Unity picks the button from these)

  Unity -> {"t":"train"}                                (retrain from Recordings/, then hot-swap)
  server -> {"t":"info", ...}
"""
import argparse
import asyncio
import json
from pathlib import Path

import uvicorn
from fastapi import FastAPI, WebSocket, WebSocketDisconnect

from brain.model import load_brain
from brain.training import format_report, train_fighter

ROOT = Path(__file__).resolve().parent
RECORDINGS_DIR = ROOT.parent / "Recordings"
MODELS_DIR = ROOT / "models"

app = FastAPI(title="Underground Ring Trainer - brain server")
brains: dict = {}             # fighter name -> (model, meta), loaded on first use
train_lock = asyncio.Lock()   # one training run at a time


def get_brain(fighter: str):
    if fighter not in brains:
        path = MODELS_DIR / f"{fighter}.pt"
        brains[fighter] = load_brain(path) if path.exists() else None
    return brains[fighter]


def info_message(fighter: str, n_features: int, n_actions: int, note: str = "") -> dict:
    brain = get_brain(fighter)
    if brain is None:
        return {"t": "info", "trained": False, "samples": 0, "val_acc": 0,
                "msg": note or "No brain yet. Record (R) and train (T)."}
    model, meta = brain
    if n_features and (model.n_inputs != n_features or model.n_actions != n_actions):
        return {"t": "info", "trained": False, "samples": 0, "val_acc": 0,
                "msg": "Saved brain doesn't match this game version. Retrain (T)."}
    r = meta["report"]
    return {"t": "info", "trained": True, "samples": r["samples"], "val_acc": round(r["val_accuracy"], 3),
            "msg": note or f"Brain ready: {r['samples']} samples, predicts your button {r['val_accuracy']:.0%}"}


@app.get("/health")
def health() -> dict:
    return {"ok": True, "brains_loaded": [name for name, b in brains.items() if b is not None]}


@app.websocket("/ws")
async def ws_endpoint(ws: WebSocket) -> None:
    await ws.accept()
    fighter, n_features, n_actions = "fighter_1", 0, 0
    try:
        while True:
            msg = json.loads(await ws.receive_text())
            kind = msg.get("t")

            if kind == "act":
                brain = get_brain(fighter)
                probs = brain[0].action_probs(msg["s"]) if brain and len(msg["s"]) == brain[0].n_inputs else None
                await ws.send_text(json.dumps({
                    "t": "act", "id": msg.get("id", 0),
                    "p": [round(p, 4) for p in probs] if probs else None,
                }))

            elif kind == "hello":
                fighter = "".join(ch for ch in str(msg.get("fighter", fighter)) if ch.isalnum() or ch in "_-")
                n_features, n_actions = int(msg.get("features", 0)), int(msg.get("actions", 0))
                await ws.send_text(json.dumps(info_message(fighter, n_features, n_actions)))

            elif kind == "train":
                note = ""
                async with train_lock:
                    try:
                        # Training runs in a worker thread so the fight on screen doesn't freeze.
                        model, meta = await asyncio.to_thread(train_fighter, fighter, RECORDINGS_DIR, MODELS_DIR)
                        brains[fighter] = (model, meta)
                        print("\n" + format_report(meta) + "\n", flush=True)
                        r = meta["report"]
                        note = f"Retrained on {r['samples']} samples: predicts your button {r['val_accuracy']:.0%}"
                    except Exception as error:  # e.g. no recordings yet
                        note = "Training failed: " + str(error).replace('"', "'").replace("\\", "/")[:160]
                        print(note, flush=True)
                await ws.send_text(json.dumps(info_message(fighter, n_features, n_actions, note)))
    except WebSocketDisconnect:
        pass


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Brain server for Underground Ring Trainer")
    parser.add_argument("--port", type=int, default=8765)
    args = parser.parse_args()
    print(f"Brain server on ws://127.0.0.1:{args.port}/ws  (Ctrl+C to stop)")
    print(f"Recordings: {RECORDINGS_DIR}\nModels:     {MODELS_DIR}")
    uvicorn.run(app, host="127.0.0.1", port=args.port, log_level="warning")
