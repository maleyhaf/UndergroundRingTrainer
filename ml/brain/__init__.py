"""The fighter's brain: model, data loading and training."""
import ctypes
import os
import sys

# Windows: load the system's C++ runtime before PyTorch does. Miniconda's Python ships an older
# msvcp140.dll that would otherwise be picked up first, and torch then fails to import with
# "WinError 1114 ... c10.dll". This file runs before any brain module imports torch.
if sys.platform == "win32":
    try:
        ctypes.WinDLL(os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32", "msvcp140.dll"))
    except OSError:
        pass  # not installed: let torch report its own error
