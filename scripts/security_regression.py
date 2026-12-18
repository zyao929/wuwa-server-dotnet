#!/usr/bin/env python3
"""Runs the production-mode security/rules regression against an isolated C# server instance."""
import json, os, shutil, signal, subprocess, sys, tempfile, time, urllib.request, pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
NODE_SRC = os.environ.get("WUWA_NODE_REF", "/root/游戏/audit_38_server_20261218/鸣潮3.8私服_服务端_2026-11-18/1_服务端代码/src")
HTTP_PORT, KCP_PORT = "15550", "13250"

def seed_player(pid, account, name, full=True):
    d = {
        "playerId": pid, "accountId": account, "name": name, "sex": 0, "level": 1, "exp": 0, "worldLevel": 1,
        "createdAt": 1, "lastLoginAt": 0, "sceneId": 8, "pos": {"x": 0, "y": 0, "z": 0}, "rot": 0,
        "currency": {"1": 0, "2": 0}, "items": {}, "roles": {}, "weapons": {}, "phantoms": [],
        "gacha": {"pity5": 0, "pity4": 0, "guaranteed": False, "total": 0, "history": [], "byPool": {}},
        "quests": {}, "activities": {},
    }
    if full:
        d["items"] = {
            "50001": {"count": 100, "uniqId": 1, "endTime": 0}, "50002": {"count": 100, "uniqId": 2, "endTime": 0},
            "50003": {"count": 1000, "uniqId": 3, "endTime": 0}, "2": {"count": 20000, "uniqId": 4, "endTime": 0},
            "36000001": {"count": 2, "uniqId": 5, "endTime": 0}, "36000002": {"count": 1, "uniqId": 6, "endTime": 0},
        }
        d["roles"] = {"1402": {"roleId": 1402, "level": 1, "exp": 0, "breach": 0, "chain": 0, "skillTree": {}, "skills": {}, "favor": {}}}
        d["weapons"] = {"902413": {"incrId": 902413, "weaponId": 21010013, "level": 1, "exp": 0, "breach": 0, "refine": 1}}
        d["phantoms"] = [{"itemId": 60000012, "uniqId": 1001, "level": 1, "exp": 0, "locked": False, "discarded": False, "mainProp": None, "viceProps": []}]
    else:
        d["roles"] = {"1402": {"roleId": 1402, "level": 1, "exp": 0, "breach": 0, "chain": 0, "skillTree": {}, "skills": {}, "favor": {}}}
    return d

def main():
    tmp = pathlib.Path(tempfile.mkdtemp(prefix="wuwa_sec_"))
    players = tmp / "players"; players.mkdir()
    (players / "100000001.json").write_text(json.dumps(seed_player(100000001, "secuser", "SecUser"), ensure_ascii=False, indent=1))
    (players / "100000002.json").write_text(json.dumps(seed_player(100000002, "otheruser", "VictimName", full=False), ensure_ascii=False, indent=1))

    env = os.environ.copy()
    env.update({
        "WUWA_ROOT": str(ROOT), "WUWA_PLAYERS_DIR": str(players), "WUWA_KCP_PORT": KCP_PORT, "WUWA_HTTP_PORT": HTTP_PORT,
        "WUWA_HTTPS": "0", "WUWA_HOST": "127.0.0.1", "WUWA_HTTP_BIND": "127.0.0.1", "WUWA_KCP_BIND": "127.0.0.1",
        "WUWA_ENCRYPT_TYPE": "0", "WUWA_VERBOSE": "1", "DOTNET_gcServer": "0", "DOTNET_GCHeapHardLimit": "0x40000000",
        "WUWA_PROTO": str(ROOT / "ProtocolData/protocol_final.proto"), "WUWA_MESSAGES": str(ROOT / "ProtocolData/protocol_final.tsv"),
        "NODE_SRC": NODE_SRC, "PROJECT_ROOT": str(ROOT), "KCP_PORT": KCP_PORT, "HTTP_PORT": HTTP_PORT,
    })
    env.pop("WUWA_DEV_MODE", None); env.pop("WUWA_DEV_TOKEN", None)
    pub = ROOT / "dist" / "linux-arm64" / "wuwa-server"
    dotnet_bin = shutil.which("dotnet") or "/root/.dotnet/dotnet"
    cmd = [str(pub)] if pub.exists() else [dotnet_bin, str(ROOT / "bin/Release/net9.0/wuwa-server.dll")]
    log = open("/tmp/wuwa_security_server.log", "w")
    srv = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
    out_lines = []
    try:
        for _ in range(120):
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{HTTP_PORT}/api/ping", timeout=1) as r:
                    if r.status == 200: break
            except Exception: time.sleep(0.25)
        else:
            print("server did not become ready"); print(open("/tmp/wuwa_security_server.log").read()[-3000:]); return 2
        r = subprocess.run(["node", str(ROOT / "scripts/security_check.js")], env=env, capture_output=True, text=True, timeout=90)
        out_lines = (r.stdout + r.stderr).splitlines()
        print("\n".join(out_lines[-60:]))
        open("/tmp/wuwa_security_regression.log", "w").write("\n".join(out_lines) + "\n")
        return r.returncode
    finally:
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=5)
        except Exception: srv.kill()
        log.close()
        shutil.rmtree(tmp, ignore_errors=True)

if __name__ == "__main__":
    sys.exit(main())
