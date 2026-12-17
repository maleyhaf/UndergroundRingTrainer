"""The fighter's brain: a small neural network (MLP).

Input : the situation, as numbers (51 values from Unity's StateEncoder).
Output: one score per button (11 buttons). Softmax turns the scores into
        probabilities: "in this situation, how likely would my trainer press each button?"
"""
from pathlib import Path

import torch
from torch import nn


class FighterBrain(nn.Module):
    def __init__(self, n_inputs: int, n_actions: int, hidden: int = 64):
        super().__init__()
        self.n_inputs = n_inputs
        self.n_actions = n_actions
        self.hidden = hidden
        self.net = nn.Sequential(
            nn.Linear(n_inputs, hidden),
            nn.ReLU(),
            nn.Linear(hidden, hidden),
            nn.ReLU(),
            nn.Linear(hidden, n_actions),  # raw scores ("logits"), one per button
        )

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return self.net(x)

    @torch.no_grad()
    def action_probs(self, state) -> list:
        """One situation in, a probability for each button out."""
        x = torch.as_tensor(state, dtype=torch.float32).reshape(1, -1)
        return torch.softmax(self.net(x), dim=1)[0].tolist()


def save_brain(path: Path, model: FighterBrain, meta: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    torch.save(
        {
            "state_dict": model.state_dict(),
            "n_inputs": model.n_inputs,
            "n_actions": model.n_actions,
            "hidden": model.hidden,
            "meta": meta,
        },
        path,
    )


def load_brain(path: Path):
    """Returns (model, meta). Raises FileNotFoundError if this fighter has no brain yet."""
    blob = torch.load(path, map_location="cpu", weights_only=True)
    model = FighterBrain(blob["n_inputs"], blob["n_actions"], blob["hidden"])
    model.load_state_dict(blob["state_dict"])
    model.eval()
    return model, blob["meta"]
