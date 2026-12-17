"""Train a fighter's brain from its recordings.

    python train.py                 # trains fighter_1 from ../Recordings
    python train.py --fighter fighter_2
"""
import argparse
from pathlib import Path

from brain.training import format_report, train_fighter

ROOT = Path(__file__).resolve().parent


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--fighter", default="fighter_1")
    parser.add_argument("--recordings", type=Path, default=ROOT.parent / "Recordings")
    parser.add_argument("--models", type=Path, default=ROOT / "models")
    parser.add_argument("--hidden", type=int, default=64, help="neurons per hidden layer")
    parser.add_argument("--seed", type=int, default=0)
    args = parser.parse_args()

    _, meta = train_fighter(args.fighter, args.recordings, args.models, hidden=args.hidden, seed=args.seed)
    print(format_report(meta))
    print(f"\nSaved to {args.models / (args.fighter + '.pt')}")


if __name__ == "__main__":
    main()
