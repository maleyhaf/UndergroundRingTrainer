# The fighter's brain (Python)

A small PyTorch network that learns to press the buttons you press. Unity talks to it over a
local WebSocket; nothing leaves your machine.

## Setup (once)

From this `ml` folder, in a terminal (Anaconda Prompt works):

```
python -m venv .venv
.venv\Scripts\activate
pip install -r requirements.txt
```

## Every session

```
.venv\Scripts\activate
python server.py
```

Leave it running, then press Play in Unity.

| In Unity | What happens |
|---|---|
| **R** | Start / stop recording how you fight (saved to `../Recordings`) |
| **T** | Train the brain on all your recordings (a few seconds), then use it right away |
| **Tab** | Who drives your fighter: You → Trained brain → Rookie |
| **F1** | Shows the brain's top three choices and their chances each decision |

The server prints a training report every time you press T. You can also train without Unity:
`python train.py`.

## Files

| File | What it does |
|---|---|
| `brain/model.py` | The network: 51 numbers in → 64 → 64 → 11 button probabilities out |
| `brain/data.py` | Reads the recordings; holds out the last 20% of each session as a test |
| `brain/training.py` | Behavior cloning (the training loop) and the report |
| `train.py` | Train from the command line |
| `server.py` | The WebSocket server Unity connects to (`ws://127.0.0.1:8765/ws`) |
| `models/` | Saved brains, one `.pt` file per fighter (created by training, not in git) |
