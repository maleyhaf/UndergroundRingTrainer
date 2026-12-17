"""Behavior cloning: teach the brain to press what the trainer pressed.

For every recorded sample we show the network the situation and ask "which button?".
Cross-entropy loss measures how surprised it was by the trainer's real choice; the optimizer
nudges the weights to be less surprised next time. Repeat over the whole dataset many times.
"""
import copy
import time
from pathlib import Path

import numpy as np
import torch
from torch import nn

from .data import Dataset, load_recordings, split_by_time
from .model import FighterBrain, save_brain


def train_brain(data: Dataset, hidden: int = 64, max_epochs: int = 300, patience: int = 40,
                lr: float = 1e-3, weight_decay: float = 1e-4, batch_size: int = 64, seed: int = 0):
    """Returns (model, report). The report is plain numbers/strings so it can be saved and shown."""
    torch.manual_seed(seed)
    np.random.seed(seed)
    torch.set_num_threads(1)
    started = time.time()

    n_actions = len(data.action_names)
    train_idx, val_idx = split_by_time(data)
    x_train = torch.from_numpy(data.states[train_idx])
    y_train = torch.from_numpy(data.actions[train_idx])
    w_train = torch.from_numpy(data.weights[train_idx])
    x_val = torch.from_numpy(data.states[val_idx])
    y_val = torch.from_numpy(data.actions[val_idx])

    model = FighterBrain(data.states.shape[1], n_actions, hidden)
    optimizer = torch.optim.Adam(model.parameters(), lr=lr, weight_decay=weight_decay)
    loss_fn = nn.CrossEntropyLoss(reduction="none")  # per-sample, so sample weights can apply

    best_val, best_state, best_epoch, since_best = float("inf"), None, 0, 0
    for epoch in range(1, max_epochs + 1):
        model.train()
        order = torch.randperm(len(x_train))
        for start in range(0, len(order), batch_size):
            batch = order[start:start + batch_size]
            loss = (loss_fn(model(x_train[batch]), y_train[batch]) * w_train[batch]).mean()
            optimizer.zero_grad()
            loss.backward()
            optimizer.step()

        # Early stopping: keep the version that does best on the held-out part, and stop once it
        # stops improving. Past that point the network is just memorising the training samples.
        model.eval()
        with torch.no_grad():
            val_loss = loss_fn(model(x_val), y_val).mean().item() if len(x_val) else 0.0
        if val_loss < best_val - 1e-4:
            best_val, best_state, best_epoch, since_best = val_loss, copy.deepcopy(model.state_dict()), epoch, 0
        else:
            since_best += 1
            if since_best >= patience:
                break
    if best_state is not None:
        model.load_state_dict(best_state)
    model.eval()

    # ---- Report ----
    with torch.no_grad():
        val_probs = torch.softmax(model(x_val), dim=1) if len(x_val) else torch.zeros(0, n_actions)
    val_pred = val_probs.argmax(dim=1)
    val_acc = (val_pred == y_val).float().mean().item() if len(x_val) else 0.0
    top3 = val_probs.topk(min(3, n_actions), dim=1).indices
    val_top3 = (top3 == y_val.unsqueeze(1)).any(dim=1).float().mean().item() if len(x_val) else 0.0

    counts = np.bincount(data.actions, minlength=n_actions)
    your_mix = counts / counts.sum()
    majority = int(np.bincount(data.actions[train_idx], minlength=n_actions).argmax())
    baseline = float((data.actions[val_idx] == majority).mean()) if len(val_idx) else 0.0
    val_counts = np.bincount(data.actions[val_idx], minlength=n_actions)
    your_val_mix = val_counts / max(1, val_counts.sum())
    brain_val_mix = val_probs.mean(dim=0).numpy() if len(x_val) else np.zeros(n_actions)

    per_action = []
    for a, name in enumerate(data.action_names):
        mask = y_val == a
        per_action.append({
            "action": name,
            "demonstrated": int(counts[a]),
            "your_share": float(your_mix[a]),
            "your_share_held_out": float(your_val_mix[a]),
            "brain_share_held_out": float(brain_val_mix[a]),
            "recall": float((val_pred[mask] == a).float().mean().item()) if mask.any() else None,
        })

    report = {
        "samples": len(data),
        "train_samples": int(len(train_idx)),
        "val_samples": int(len(val_idx)),
        "sessions": list(data.sessions),
        "skipped_files": [f"{name}: {why}" for name, why in data.skipped],
        "epochs_run": epoch,
        "best_epoch": best_epoch,
        "val_accuracy": val_acc,
        "val_top3_accuracy": val_top3,
        "baseline_accuracy": baseline,
        "baseline_action": data.action_names[majority],
        "never_demonstrated": [n for n, c in zip(data.action_names, counts) if c == 0],
        "per_action": per_action,
        "seconds": round(time.time() - started, 2),
    }
    return model, report


def train_fighter(fighter: str, recordings_dir: Path, models_dir: Path, **kwargs):
    """Load this fighter's recordings, train a fresh brain, save it. Returns (model, meta)."""
    data = load_recordings(recordings_dir, fighter)
    model, report = train_brain(data, **kwargs)
    meta = {
        "fighter": fighter,
        "features": data.feature_names,
        "actions": data.action_names,
        "report": report,
    }
    save_brain(Path(models_dir) / f"{fighter}.pt", model, meta)
    return model, meta


def format_report(meta: dict) -> str:
    r = meta["report"]
    lines = [
        f"Fighter: {meta['fighter']}",
        f"Data:    {r['samples']} samples from {len(r['sessions'])} session(s) "
        f"({r['samples'] / 10 / 60:.1f} min of fighting); "
        f"{r['train_samples']} to learn from, {r['val_samples']} held out to test",
    ]
    for s in r["skipped_files"]:
        lines.append(f"         skipped {s}")
    lines += [
        f"Trained: {r['epochs_run']} passes over the data in {r['seconds']}s (best at pass {r['best_epoch']})",
        "",
        "How well does it predict YOUR button on situations it never saw?",
        f"  exact button:        {r['val_accuracy']:.0%}",
        f"  in its top 3:        {r['val_top3_accuracy']:.0%}",
        f"  (always guessing '{r['baseline_action']}' would score {r['baseline_accuracy']:.0%})",
        "",
        "Button mix on the held-out part: you vs the brain",
        f"  {'button':<12} {'you':>6} {'brain':>6}   demonstrated (all data)",
    ]
    for p in r["per_action"]:
        lines.append(f"  {p['action']:<12} {p['your_share_held_out']:>6.0%} {p['brain_share_held_out']:>6.0%}   "
                     f"{p['demonstrated']}")
    if r["never_demonstrated"]:
        lines += ["", "Never demonstrated, so the brain will (almost) never do it: "
                  + ", ".join(r["never_demonstrated"])]
    return "\n".join(lines)
