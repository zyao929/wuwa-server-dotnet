#!/usr/bin/env python3
"""Starts C# server in production mode with temp players; runs scripts/quest_save_failure_check.js."""
import json, os, shutil, signal, subprocess, sys, tempfile, time, urllib.request, pathlib
ROOT = pathlib.Path(__file__).resolve().parent.parent
NODE_SRC = os.environ.get("WUWA_NODE_REF", str(ROOT / "tools" / "node_ref_client"))
HTTP_PORT, KCP_PORT = "15592", "13292"
def player():
    return {
        "playerId": 100000001, "accountId": "questuser", "name": "QuestUser", "sex": 0, "level": 1, "exp": 0, "worldLevel": 1,
        "createdAt": 1, "lastLoginAt": 0, "sceneId": 8, "pos": {"x": 0, "y": 0, "z": 0}, "rot": 0, "currency": {"1": 0, "2": 0},
        "items": {"50001": {"count": 100, "uniqId": 1, "endTime": 0}},
        "roles": {"1402": {"roleId": 1402, "level": 1, "exp": 0, "breach": 0, "chain": 0, "skillTree": {}, "skills": {}, "favor": {}}},
        "weapons": {}, "phantoms": [], "gacha": {"pity5": 0, "pity4": 0, "guaranteed": False, "total": 0, "history": [], "byPool": {}},
        "quests": {
            "states": {"139000025": 1, "139000026": 2},
            "trees": {"139000026": {"treeId": 2001, "owner": 0, "nodes": {"163": 2, "181": 2}, "child": {}}},
            "nextTreeId": 2001, "tracked": 0, "focus": 0, "deter": False, "finishedChild": [], "redDots": {},
        }, "activities": {},
    }
def main():
    tmp = pathlib.Path(tempfile.mkdtemp(prefix="wuwa_qsave_")); players = tmp / "players"; players.mkdir()
    (players / "100000001.json").write_text(json.dumps(player(), ensure_ascii=False, indent=1))
    env = os.environ.copy()
    env.update({
        "WUWA_ROOT": str(ROOT), "WUWA_PLAYERS_DIR": str(players), "WUWA_KCP_PORT": KCP_PORT, "WUWA_HTTP_PORT": HTTP_PORT,
        "WUWA_HTTPS": "0", "WUWA_HOST": "127.0.0.1", "WUWA_HTTP_BIND": "127.0.0.1", "WUWA_KCP_BIND": "127.0.0.1",
        "WUWA_PROTO": str(ROOT / "ProtocolData/protocol_final.proto"), "WUWA_MESSAGES": str(ROOT / "ProtocolData/protocol_final.tsv"),
        "NODE_SRC": NODE_SRC, "PROJECT_ROOT": str(ROOT), "KCP_PORT": KCP_PORT, "HTTP_PORT": HTTP_PORT, "PLAYERS_DIR": str(players),
        "DOTNET_gcServer": "0", "DOTNET_GCHeapHardLimit": "0x40000000",
    })
    for k in ("WUWA_ENCRYPT_TYPE", "WUWA_DEV_MODE", "WUWA_DEV_TOKEN", "WUWA_QUIET", "WUWA_NO_HTTP", "WUWA_ADMIN_TOKEN"):
        env.pop(k, None)
    pub = ROOT / "dist" / "linux-arm64" / "wuwa-server"
    cmd = [str(pub)] if pub.exists() else [shutil.which("dotnet") or "/root/.dotnet/dotnet", str(ROOT / "bin/Release/net9.0/wuwa-server.dll")]
    log = open("/tmp/wuwa_qsave_server.log", "w")
    srv = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
    try:
        for _ in range(200):
            if srv.poll() is not None: return 2
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{HTTP_PORT}/api/ping", timeout=1) as r:
                    if r.status == 200: break
            except Exception: time.sleep(0.25)
        else: return 2
        r = subprocess.run(["node", str(ROOT / "scripts/quest_save_failure_check.js")], env=env, capture_output=True, text=True, timeout=120)
        print(r.stdout[-3000:]);
        if r.stderr: print(r.stderr[-1000:])
        saved = json.loads((players / "100000001.json").read_text())
        q = saved.get("quests", {})
        st = q.get("states", {}); trees = q.get("trees") or {}
        print("saved states:", st, "trees:", list(trees.keys()), "deter:", q.get("deter"), "redDots:", q.get("redDots"))
        if r.returncode == 0:
            if st.get("139000025") != 2 or st.get("139000026") != 4 or "139000026" in trees or "139000025" not in trees:
                print("  FAIL saved-state verification after save-failure rollbacks"); return 1
            tr25 = trees.get("139000025") or {}
            if not any(v == 4 for v in (tr25.get("nodes") or {}).values()):
                print("  FAIL 139000025 saved tree has no completed node"); return 1
        return r.returncode
    finally:
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=8)
        except Exception: srv.kill()
        log.close(); shutil.rmtree(tmp, ignore_errors=True)
if __name__ == "__main__": sys.exit(main())
