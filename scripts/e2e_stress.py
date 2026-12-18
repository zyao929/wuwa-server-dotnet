#!/usr/bin/env python3
"""Production-mode end-to-end: 9 encrypted KCP clients, table reads, concurrent economy, restart recovery."""
import json, os, shutil, signal, subprocess, sys, tempfile, time, urllib.request, pathlib
ROOT = pathlib.Path(__file__).resolve().parent.parent
NODE_SRC = os.environ.get("WUWA_NODE_REF", str(ROOT / "tools" / "node_ref_client"))
HTTP_PORT, KCP_PORT = "15570", "13270"

def seed():
    return {
        "playerId": 100000001, "accountId": "stressuser", "name": "StressUser", "sex": 0, "level": 1, "exp": 0, "worldLevel": 1,
        "createdAt": 1, "lastLoginAt": 0, "sceneId": 8, "pos": {"x": 0, "y": 0, "z": 0}, "rot": 0, "currency": {"1": 0, "2": 0},
        "items": {"50001": {"count": 100, "uniqId": 1, "endTime": 0}, "50002": {"count": 100, "uniqId": 2, "endTime": 0},
                  "50003": {"count": 1000, "uniqId": 3, "endTime": 0}, "2": {"count": 20000, "uniqId": 4, "endTime": 0}},
        "roles": {"1402": {"roleId": 1402, "level": 1, "exp": 0, "breach": 0, "chain": 0, "skillTree": {}, "skills": {}, "favor": {}}},
        "weapons": {"902413": {"incrId": 902413, "weaponId": 21010013, "level": 1, "exp": 0, "breach": 0, "refine": 1}},
        "phantoms": [], "gacha": {"pity5": 0, "pity4": 0, "guaranteed": False, "total": 0, "history": [], "byPool": {}},
        "quests": {}, "activities": {},
    }

def start(env, log):
    dotnet_bin = shutil.which("dotnet") or "/root/.dotnet/dotnet"
    pub = ROOT / "dist" / "linux-arm64" / "wuwa-server"
    cmd = [str(pub)] if pub.exists() else [dotnet_bin, str(ROOT / "bin/Release/net9.0/wuwa-server.dll")]
    p = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
    for _ in range(160):
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{HTTP_PORT}/api/ping", timeout=1) as r:
                if r.status == 200: return p
        except Exception: time.sleep(0.25)
    print("server not ready"); print(open("/tmp/wuwa_e2e_server.log").read()[-3000:]); raise SystemExit(2)

def run_node(env, phase, state):
    e = env.copy(); e.update({"PHASE": phase, "STATE_FILE": state})
    r = subprocess.run(["node", str(ROOT / "scripts/e2e_stress.js")], env=e, capture_output=True, text=True, timeout=120)
    lines = (r.stdout + r.stderr).splitlines()
    print("\n".join("  " + x if x.strip() else x for x in lines[-40:]))
    open(f"/tmp/wuwa_e2e_phase{phase}.log", "w").write("\n".join(lines) + "\n")
    return r.returncode

def main():
    tmp = pathlib.Path(tempfile.mkdtemp(prefix="wuwa_e2e_")); players = tmp / "players"; players.mkdir()
    (players / "100000001.json").write_text(json.dumps(seed(), ensure_ascii=False, indent=1))
    env = os.environ.copy()
    env.update({
        "WUWA_ROOT": str(ROOT), "WUWA_PLAYERS_DIR": str(players), "WUWA_KCP_PORT": KCP_PORT, "WUWA_HTTP_PORT": HTTP_PORT,
        "WUWA_HTTPS": "0", "WUWA_HOST": "127.0.0.1", "WUWA_HTTP_BIND": "127.0.0.1", "WUWA_KCP_BIND": "127.0.0.1",
        "WUWA_PROTO": str(ROOT / "ProtocolData/protocol_final.proto"), "WUWA_MESSAGES": str(ROOT / "ProtocolData/protocol_final.tsv"),
        "NODE_SRC": NODE_SRC, "PROJECT_ROOT": str(ROOT), "KCP_PORT": KCP_PORT, "HTTP_PORT": HTTP_PORT,
        "DOTNET_gcServer": "0", "DOTNET_GCHeapHardLimit": "0x40000000",
    })
    # Production defaults: no DEV_MODE / DEV_TOKEN / ENCRYPT_TYPE => requires HTTP token + h5n=2 AES.
    for k in ("WUWA_ENCRYPT_TYPE", "WUWA_DEV_MODE", "WUWA_DEV_TOKEN", "WUWA_QUIET", "WUWA_NO_HTTP"): env.pop(k, None)
    log = open("/tmp/wuwa_e2e_server.log", "w")
    srv = start(env, log)
    rc = 0
    try:
        print("=== Phase 1: login -> h5n=2 -> tables -> 9-way concurrent economy ===")
        rc = run_node(env, "1", str(tmp / "state.json"))
        if rc != 0: return rc
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=8)
        except Exception: srv.kill()
        time.sleep(0.5)
        print("=== Phase 2: server restart -> restore token/session/save checks ===")
        srv = start(env, log)
        rc = run_node(env, "2", str(tmp / "state.json"))
        return rc
    finally:
        try: srv.send_signal(signal.SIGTERM)
        except Exception: pass
        try: srv.wait(timeout=8)
        except Exception: srv.kill()
        log.close(); shutil.rmtree(tmp, ignore_errors=True)

if __name__ == "__main__": sys.exit(main())
