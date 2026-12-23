import json
import os
import queue
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path


RUNTIME = Path(__file__).resolve().parents[1] / "Runtime"
TIMEOUT = 20


def child_commands(pid):
    if sys.platform.startswith("linux"):
        commands = []
        for path in Path("/proc").glob("[0-9]*"):
            try:
                if int((path / "stat").read_text().rsplit(")", 1)[1].split()[1]) == pid:
                    commands.append((path / "cmdline").read_bytes().decode(errors="replace"))
            except (OSError, ValueError, IndexError):
                continue
        return commands
    if os.name == "nt":
        shell = shutil.which("powershell") or shutil.which("pwsh")
        if shell:
            try:
                result = subprocess.run(
                    [shell, "-NoProfile", "-NonInteractive", "-Command",
                     f'Get-CimInstance Win32_Process -Filter "ParentProcessId={pid}" '
                     "| Select-Object -ExpandProperty CommandLine"],
                    capture_output=True, text=True, errors="replace", timeout=5, check=True,
                )
                return result.stdout.splitlines()
            except (OSError, subprocess.SubprocessError):
                pass
    return None


class LauncherTest(unittest.TestCase):
    def test_release_switch(self):
        current = json.loads((RUNTIME / "current.json").read_text(encoding="utf-8-sig"))["current"]
        release = RUNTIME / "releases" / current
        with tempfile.TemporaryDirectory() as tmp:
            runtime = Path(tmp) / "Runtime"
            launcher = runtime / "Launcher"
            shutil.copytree(RUNTIME / "Launcher", launcher)
            for name in ("a", "b"):
                shutil.copytree(release, runtime / "releases" / name)

            def switch(name):
                pending = runtime / "current.json.tmp"
                pending.write_text(json.dumps({"current": name}), encoding="utf-8")
                pending.replace(runtime / "current.json")

            switch("a")
            with subprocess.Popen(
                ["dotnet", str(launcher / "PhysSE.Launcher.dll")],
                cwd=tmp, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                text=True, encoding="utf-8", bufsize=1,
            ) as proc:
                lines = queue.Queue()

                def read_stdout():
                    try:
                        for line in proc.stdout:
                            lines.put(line)
                    finally:
                        lines.put(None)

                reader = threading.Thread(target=read_stdout, daemon=True)
                reader.start()

                def rpc(method, request_id=None, params=None):
                    message = {"jsonrpc": "2.0", "method": method}
                    if request_id is not None:
                        message["id"] = request_id
                    if params is not None:
                        message["params"] = params
                    proc.stdin.write(json.dumps(message) + "\n")
                    proc.stdin.flush()
                    if request_id is None:
                        return
                    deadline = time.monotonic() + TIMEOUT
                    while True:
                        try:
                            line = lines.get(timeout=max(0, deadline - time.monotonic()))
                        except queue.Empty:
                            self.fail(f"Timeout waiting for {method}")
                        self.assertIsNotNone(line, f"Unexpected EOF during {method}")
                        response = json.loads(line)
                        self.assertEqual(response["jsonrpc"], "2.0")
                        if "id" not in response:
                            self.assertIn("method", response)
                            continue
                        self.assertEqual(response["id"], request_id)
                        self.assertNotIn("error", response)
                        return response["result"]

                def check_release(name, required=False):
                    deadline = time.monotonic() + 8
                    while True:
                        commands = child_commands(proc.pid)
                        paths = [cmd.replace("\\", "/").lower() for cmd in commands or []]
                        if any(f"/releases/{name}/" in path for path in paths):
                            return True
                        if not required and not any("/releases/" in path for path in paths):
                            return False
                        if time.monotonic() >= deadline:
                            self.fail(f"Expected release {name}, child commands: {commands}")
                        time.sleep(0.2)

                try:
                    result = rpc("initialize", 1, {
                        "protocolVersion": "2024-11-05",
                        "capabilities": {},
                        "clientInfo": {"name": "launcher-test", "version": "1.0"},
                    })
                    self.assertIn("protocolVersion", result)
                    self.assertIn("capabilities", result)
                    self.assertIn("serverInfo", result)
                    rpc("notifications/initialized")
                    self.assertEqual(rpc("ping", 2), {})
                    tools = rpc("tools/list", 3)["tools"]
                    self.assertIsInstance(tools, list)
                    self.assertTrue(tools)
                    observable = check_release("a")

                    switch("b")
                    self.assertEqual(rpc("tools/list", 4)["tools"], tools)
                    check_release("b", observable)
                    self.assertEqual(rpc("ping", 5), {})

                    switch("missing")
                    self.assertEqual(rpc("ping", 6), {})
                    self.assertEqual(rpc("tools/list", 7)["tools"], tools)
                    check_release("b", observable)

                    proc.stdin.close()
                    self.assertEqual(proc.wait(timeout=TIMEOUT), 0)
                    reader.join(timeout=TIMEOUT)
                    self.assertFalse(reader.is_alive(), "stdout did not reach EOF")
                finally:
                    if proc.poll() is None:
                        proc.kill()
                        proc.wait(timeout=TIMEOUT)


if __name__ == "__main__":
    unittest.main()
