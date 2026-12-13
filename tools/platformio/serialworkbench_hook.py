"""
SerialWorkBench — Optional PlatformIO Pre/Post-Upload Hook

Automatically asks a running SerialWorkBench instance to release ONLY the COM port
being flashed right before esptool/avrdude/stm32flash runs, and resumes it immediately
after upload completes (leaving all other monitored microcontrollers LIVE).

Skips silently (<5 ms) if:
  - SerialWorkBench is not running, OR
  - UPLOAD_PORT is not a COM port (e.g. ST-LINK SWD, AVRISP mkII ISP).

Usage (per-project in platformio.ini):
    extra_scripts = pre:C:/Projects/SerialWorkBench/tools/platformio/serialworkbench_hook.py

Usage (global once via Windows User environment variable):
    PLATFORMIO_EXTRA_SCRIPTS=pre:C:/Projects/SerialWorkBench/tools/platformio/serialworkbench_hook.py
"""

import atexit
import re
import time

Import("env")  # noqa: F821 (injected by PlatformIO SCons)

PIPE_PATH = r"\\.\pipe\SerialWorkBench"
_COM_REGEX = re.compile(r"^(?:\\\\\.\\)?(COM\d+)$", re.IGNORECASE)
_released_ports = set()


def _send_pipe_command(command: str) -> bool:
    try:
        with open(PIPE_PATH, "r+b", buffering=0) as pipe:
            pipe.write((command + "\n").encode("utf-8"))
            pipe.flush()
            response = pipe.readline().decode("utf-8", errors="ignore").strip()
            return response.startswith("OK")
    except OSError:
        # SerialWorkBench is not running — silent fast no-op
        return False


def _resolve_com_port(pio_env):
    port = pio_env.subst("$UPLOAD_PORT").strip()
    if not port:
        try:
            pio_env.AutodetectUploadPort()
            port = pio_env.subst("$UPLOAD_PORT").strip()
        except Exception:
            return None

    match = _COM_REGEX.match(port)
    return match.group(1).upper() if match else None


def _before_upload(source, target, env):
    com_port = _resolve_com_port(env)
    if not com_port:
        # Non-COM programmer (e.g. ST-LINK SWD, AVRISP mkII ISP) -> leave all COM ports untouched
        return

    if _send_pipe_command(f"RELEASE {com_port} PlatformIO"):
        _released_ports.add(com_port)
        # Brief settle window for Windows USB-serial driver handle cleanup
        time.sleep(0.08)


def _after_upload(source, target, env):
    com_port = _resolve_com_port(env)
    if com_port and com_port in _released_ports:
        _released_ports.discard(com_port)
        time.sleep(0.12)
        _send_pipe_command(f"RESUME {com_port}")


def _cleanup_on_exit():
    for com_port in list(_released_ports):
        _released_ports.discard(com_port)
        _send_pipe_command(f"RESUME {com_port}")


atexit.register(_cleanup_on_exit)
env.AddPreAction("upload", _before_upload)  # noqa: F821
env.AddPostAction("upload", _after_upload)  # noqa: F821
