"""Ustavi MPI procese, ki na delavcu ostanejo po prekinjeni povezavi.

Brez tega cakajo na sporocila, ki jih ne bo, in pri tem zasedajo procesor.
Na drugem racunalniku ga pozene tunel, ko se zapre (glej cluster_service.py).
"""
import os
import signal

for entry in os.listdir("/proc"):
    if not entry.isdigit() or int(entry) == os.getpid():
        continue
    try:
        with open(f"/proc/{entry}/cmdline", "rb") as handle:
            argv = handle.read().split(b"\0")
        name = os.path.basename(argv[0])
        program = argv[1] if name.startswith(b"python") and len(argv) > 1 else argv[0]
        if name in (b"orted", b"prted") or program.startswith(b"/app/"):
            os.kill(int(entry), signal.SIGKILL)
    except OSError:
        pass
