"""Loads the training recordings Unity writes (Recordings/*.jsonl).

Each file: a header line (feature names, button names, format version), then one line per sample:
    {"state": [51 numbers], "action": 7, "weight": 1, "session": "...", "source": "show", ...}
"""
import json
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np

SUPPORTED_VERSION = 2


@dataclass
class Dataset:
    states: np.ndarray            # (N, n_features) float32
    actions: np.ndarray           # (N,) int64, index of the button pressed
    weights: np.ndarray           # (N,) float32, how much each sample counts
    session_index: np.ndarray     # (N,) which session each sample came from
    sessions: list                # session ids, in time order
    feature_names: list
    action_names: list
    skipped: list = field(default_factory=list)  # (file name, reason)

    def __len__(self) -> int:
        return len(self.actions)


def load_recordings(recordings_dir: Path, fighter: str) -> Dataset:
    states, actions, weights, sess_idx, sessions, skipped = [], [], [], [], [], []
    feature_names = action_names = None

    for path in sorted(Path(recordings_dir).glob(f"{fighter}_*.jsonl")):
        with open(path, encoding="utf-8") as f:
            lines = [line for line in f if line.strip()]
        if not lines:
            skipped.append((path.name, "empty file"))
            continue
        header = json.loads(lines[0])
        if header.get("type") != "header" or header.get("version") != SUPPORTED_VERSION:
            skipped.append((path.name, f"format version {header.get('version')} (need {SUPPORTED_VERSION})"))
            continue
        if feature_names is None:
            feature_names, action_names = header["features"], header["actions"]
        elif header["features"] != feature_names or header["actions"] != action_names:
            skipped.append((path.name, "different features/buttons than the other recordings"))
            continue
        if len(lines) == 1:
            skipped.append((path.name, "no samples"))
            continue

        sessions.append(header["session"])
        for line in lines[1:]:
            sample = json.loads(line)
            states.append(sample["state"])
            actions.append(sample["action"])
            weights.append(sample.get("weight", 1))
            sess_idx.append(len(sessions) - 1)

    if not states:
        raise ValueError(
            f"No usable recordings for '{fighter}' in {recordings_dir}. "
            "In Unity: press R while fighting to record, R again to stop."
        )

    return Dataset(
        states=np.asarray(states, dtype=np.float32),
        actions=np.asarray(actions, dtype=np.int64),
        weights=np.asarray(weights, dtype=np.float32),
        session_index=np.asarray(sess_idx, dtype=np.int64),
        sessions=sessions,
        feature_names=feature_names,
        action_names=action_names,
        skipped=skipped,
    )


def split_by_time(data: Dataset, val_fraction: float = 0.2):
    """Hold out the LAST part of every session for testing.

    Samples 0.1s apart are nearly identical, so a random split would let the model "peek" at
    its own test. Holding out a continuous stretch is an honest test: situations it never saw.
    """
    train_idx, val_idx = [], []
    for s in range(len(data.sessions)):
        idx = np.nonzero(data.session_index == s)[0]
        cut = int(round(len(idx) * (1 - val_fraction)))
        train_idx.extend(idx[:cut])
        val_idx.extend(idx[cut:])
    return np.asarray(train_idx), np.asarray(val_idx)
