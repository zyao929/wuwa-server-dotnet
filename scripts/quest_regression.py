#!/usr/bin/env python3
"""Production-mode quest-system regression (h5n=2 AES). Phase 1: main quest chain & requests; Phase 2: restart persistence."""
import json, os, shutil, signal, subprocess, sys, tempfile, time, urllib.request, pathlib
ROOT = pathlib.Path(__file__).resolve().parent.parent
NODE_SRC = os.environ.get("WUWA_NODE_REF", str(ROOT / "tools" / "node_ref_client"))
HTTP_PORT, KCP_PORT = "15590", "13290"

def player(pid, account, name, items):
    return {
        "playerId": pid, "accountId": account, "name": name, "sex": 0, "level": 1, "exp": 0, "worldLevel": 1,
        "createdAt": 1, "lastLoginAt": 0, "sceneId": 8, "pos": {"x": 0, "y": 0, "z": 0}, "rot": 0, "currency": {"1": 0, "2": 0},
        "items": items,
        "roles": {"1402": {"roleId": 1402, "level": 1, "exp": 0, "breach": 0, "chain": 0, "skillTree": {}, "skills": {}, "favor": {}}},
        "weapons": {}, "phantoms": [], "gacha": {"pity5": 0, "pity4": 0, "guaranteed": False, "total": 0, "history": [], "byPool": {}},
        "quests": {}, "activities": {},
    }

def ready(port, proc):
    for _ in range(200):
        if proc.poll() is not None: return False
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/api/ping", timeout=1) as r:
                if r.status == 200: return True
        except Exception: time.sleep(0.25)
    return False

def main():
    tmp = pathlib.Path(tempfile.mkdtemp(prefix="wuwa_quest_")); players = tmp / "players"; players.mkdir()
    (players / "100000001.json").write_text(json.dumps(player(100000001, "questuser", "QuestUser", {
        "50001": {"count": 100, "uniqId": 1, "endTime": 0},
    }), ensure_ascii=False, indent=1))
    env = os.environ.copy()
    env.update({
        "WUWA_ROOT": str(ROOT), "WUWA_PLAYERS_DIR": str(players), "WUWA_KCP_PORT": KCP_PORT, "WUWA_HTTP_PORT": HTTP_PORT,
        "WUWA_HTTPS": "0", "WUWA_HOST": "127.0.0.1", "WUWA_HTTP_BIND": "127.0.0.1", "WUWA_KCP_BIND": "127.0.0.1",
        "WUWA_PROTO": str(ROOT / "ProtocolData/protocol_final.proto"), "WUWA_MESSAGES": str(ROOT / "ProtocolData/protocol_final.tsv"),
        "NODE_SRC": NODE_SRC, "PROJECT_ROOT": str(ROOT), "KCP_PORT": KCP_PORT, "HTTP_PORT": HTTP_PORT,
        "DOTNET_gcServer": "0", "DOTNET_GCHeapHardLimit": "0x40000000",
    })
    for k in ("WUWA_ENCRYPT_TYPE", "WUWA_DEV_MODE", "WUWA_DEV_TOKEN", "WUWA_QUIET", "WUWA_NO_HTTP", "WUWA_ADMIN_TOKEN", "WUWA_MAIL_SWEEP_MS"):
        env.pop(k, None)
    pub = ROOT / "dist" / "linux-arm64" / "wuwa-server"
    cmd = [str(pub)] if pub.exists() else [shutil.which("dotnet") or "/root/.dotnet/dotnet", str(ROOT / "bin/Release/net9.0/wuwa-server.dll")]
    log = open("/tmp/wuwa_quest_server.log", "w")
    srv = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
    try:
        if not ready(HTTP_PORT, srv):
            print("server not ready"); print(open("/tmp/wuwa_quest_server.log").read()[-3000:]); return 2
        r = subprocess.run(["node", str(ROOT / "scripts/quest_check.js")], env=env, capture_output=True, text=True, timeout=240)
        lines = (r.stdout + r.stderr).splitlines(); print("\n".join(lines[-100:]))
        open("/tmp/wuwa_quest_regression.log", "w").write("\n".join(lines) + "\n")
        if r.returncode != 0:
            print("--- server log tail ---"); print(open("/tmp/wuwa_quest_server.log").read()[-1500:])
            return r.returncode
        # phase 2: restart; pass persisted tree/node ids from the saved player
        saved0 = json.loads((players / "100000001.json").read_text())
        tree0 = (saved0.get("quests", {}).get("trees") or {}).get("139000026", {})
        active_node = 0
        for k, v in (tree0.get("child") or {}).items():
            if int(v) == 3: active_node = int(k); break
        if active_node == 0:
            ns = tree0.get("nodes") or {}
            for k in ns:
                if int(ns[k]) == 2: active_node = int(k); break
        env2 = env.copy()
        env2["EXPECTED_TREE_ID"] = str(tree0.get("treeId", 0)); env2["EXPECTED_NODE_ID"] = str(active_node)
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=8)
        except Exception: srv.kill()
        log.close(); log = open("/tmp/wuwa_quest_server.log", "a")
        srv = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
        if not ready(HTTP_PORT, srv):
            print("server2 not ready"); return 2
        r2 = subprocess.run(["node", str(ROOT / "scripts/quest_restart_check.js")], env=env2, capture_output=True, text=True, timeout=120)
        lines2 = (r2.stdout + r2.stderr).splitlines(); print("\n".join(lines2[-60:]))
        open("/tmp/wuwa_quest_regression.log", "a").write("\n".join(lines2) + "\n")
        saved = json.loads((players / "100000001.json").read_text())
        q = saved.get("quests", {})
        print("  saved states:", q.get("states"), "trees:", list((q.get("trees") or {}).keys()), "tracked:", q.get("tracked"))
        return r.returncode or r2.returncode
    finally:
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=8)
        except Exception: srv.kill()
        log.close(); shutil.rmtree(tmp, ignore_errors=True)

if __name__ == "__main__": sys.exit(main())
