"""Check Tailscale Serve locally. No changes unless --apply and confirmed."""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile


def status():
    return json.loads(subprocess.check_output(
        ["tailscale", "serve", "status", "--json"], timeout=20))


def occupied(config):
    if not isinstance(config, dict):
        raise ValueError("Serve 設定を確認できません")
    used = set()
    for key, table in config.items():
        if not table:
            continue
        if key == "Foreground" or key == "Services":
            if not isinstance(table, dict):
                raise ValueError("未対応の設定形式")
            for child in table.values():
                used.update(occupied(child))
            continue
        if key not in ("TCP", "Web", "AllowFunnel") or not isinstance(table, dict):
            raise ValueError("未対応の Serve 設定: " + key)
        for name in table:
            if key != "TCP" and ":" not in name:
                raise ValueError("不明な転送設定")
            port = int(name if key == "TCP" else name.rsplit(":", 1)[1])
            if not 1 <= port <= 65535:
                raise ValueError("不明なポート")
            used.add(port)
    return used


def check(config, routes):
    conflicts = occupied(config).intersection(routes)
    if conflicts:
        raise ValueError(f"使用中のポート {sorted(conflicts)}。既存設定を上書きしません。")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("mode", choices=["windows", "ubuntu"])
    p.add_argument("--viewer", type=int, default=18743)
    p.add_argument("--publisher", type=int)
    p.add_argument("--apply", action="store_true")
    a = p.parse_args()
    ports = [a.viewer]
    if a.mode == "ubuntu":
        ports.append(18744 if a.publisher is None else a.publisher)
    elif a.publisher is not None:
        p.error("Windows 内蔵では --publisher は不要です")
    if len(set(ports)) != len(ports) or any(not 1 <= n <= 65535 or n in (18741, 18742) for n in ports):
        p.error("ポートが無効、重複、または内部用です")
    routes = {port: f"http://127.0.0.1:{18741+i}" for i, port in enumerate(ports)}
    initial = status()
    print("Serve 使用中:", sorted(occupied(initial)))
    for port, target in routes.items():
        print(f"HTTPS {port} -> {target}")
    check(initial, routes)
    if not a.apply:
        print("Serve 設定に重複なし。変更していません。")
        return
    if input("転送先とアクセス制限を確認しましたか？ 追加する場合は YES: ") != "YES":
        return
    with tempfile.NamedTemporaryFile(mode="w", dir=Path.home(), prefix="kinako-serve-",
                                     suffix=".json", delete=False, encoding="utf-8") as backup:
        json.dump(initial, backup, indent=2)
    print("変更前の設定:", backup.name)
    expected = initial
    for port, target in routes.items():
        current = status()
        if current != expected:
            raise ValueError("確認後に設定が変更されました")
        check(current, [port])
        subprocess.run(["tailscale", "serve", "--bg", f"--https={port}", target],
                       check=True, timeout=45, stdin=subprocess.DEVNULL)
        expected = status()
        web = expected.get("Web") or {}
        if not any(k.endswith(f":{port}") and v.get("Handlers", {}).get("/", {}).get("Proxy") == target
                   for k, v in web.items()):
            raise ValueError(f"追加結果を確認できません: {port}")
        print("追加確認:", port)


if __name__ == "__main__":
    try:
        main()
    except (OSError, subprocess.SubprocessError, ValueError, EOFError) as exc:
        sys.exit(f"中止: {exc}。途中まで反映された場合は tailscale serve status を確認してください。")
