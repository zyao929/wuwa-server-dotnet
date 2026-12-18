#!/usr/bin/env python3
"""Starts a production-default server (no WUWA_ENCRYPT_TYPE) and verifies the h5n=2 AES handshake end-to-end."""
import json, os, shutil, signal, subprocess, sys, tempfile, time, urllib.request, pathlib
ROOT = pathlib.Path(__file__).resolve().parent.parent
NODE_SRC = os.environ.get("WUWA_NODE_REF", "/root/游戏/audit_38_server_20261218/鸣潮3.8私服_服务端_2026-11-18/1_服务端代码/src")
HTTP_PORT, KCP_PORT = "15551", "13251"

def main():
    tmp = pathlib.Path(tempfile.mkdtemp(prefix="wuwa_enc_")); players = tmp / "players"; players.mkdir()
    d = json.loads((ROOT / "scripts" / "security_seed.json").read_text()) if (ROOT / "scripts" / "security_seed.json").exists() else None
    if d is None:
        d = {
            "playerId": 100000001, "accountId": "secuser", "name": "SecUser", "sex": 0, "level": 1, "exp": 0, "worldLevel": 1,
            "createdAt": 1, "lastLoginAt": 0, "sceneId": 8, "pos": {"x": 0, "y": 0, "z": 0}, "rot": 0, "currency": {"1": 0, "2": 0},
            "items": {"50001": {"count": 100, "uniqId": 1, "endTime": 0}}, "roles": {"1402": {"roleId": 1402, "level": 1, "exp": 0, "breach": 0, "chain": 0, "skillTree": {}, "skills": {}, "favor": {}}},
            "weapons": {}, "phantoms": [], "gacha": {"pity5": 0, "pity4": 0, "guaranteed": False, "total": 0, "history": [], "byPool": {}}, "quests": {}, "activities": {},
        }
    (players / "100000001.json").write_text(json.dumps(d, ensure_ascii=False))
    env = os.environ.copy()
    env.update({
        "WUWA_ROOT": str(ROOT), "WUWA_PLAYERS_DIR": str(players), "WUWA_KCP_PORT": KCP_PORT, "WUWA_HTTP_PORT": HTTP_PORT,
        "WUWA_HTTPS": "0", "WUWA_HOST": "127.0.0.1", "WUWA_HTTP_BIND": "127.0.0.1", "WUWA_KCP_BIND": "127.0.0.1",
        "DOTNET_gcServer": "0", "DOTNET_GCHeapHardLimit": "0x40000000",
        "WUWA_PROTO": str(ROOT / "ProtocolData/protocol_final.proto"), "WUWA_MESSAGES": str(ROOT / "ProtocolData/protocol_final.tsv"),
        "NODE_SRC": NODE_SRC, "KCP_PORT": KCP_PORT, "HTTP_PORT": HTTP_PORT,
    })
    for k in ("WUWA_ENCRYPT_TYPE", "WUWA_DEV_MODE", "WUWA_DEV_TOKEN"): env.pop(k, None)  # => production default (AES h5n=2)
    pub = ROOT / "dist" / "linux-arm64" / "wuwa-server"
    dotnet_bin = shutil.which("dotnet") or "/root/.dotnet/dotnet"
    cmd = [str(pub)] if pub.exists() else [dotnet_bin, str(ROOT / "bin/Release/net9.0/wuwa-server.dll")]
    log = open("/tmp/wuwa_enc_server.log", "w")
    srv = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
    try:
        for _ in range(120):
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{HTTP_PORT}/api/ping", timeout=1) as r:
                    if r.status == 200: break
            except Exception: time.sleep(0.25)
        else:
            print("server not ready"); print(open("/tmp/wuwa_enc_server.log").read()[-2000:]); return 2
        r = subprocess.run(["node", str(ROOT / "scripts/encryption_check.js")], env=env, capture_output=True, text=True, timeout=60)
        out = (r.stdout + r.stderr).splitlines()
        print("\n".join(out[-30:]))
        open("/tmp/wuwa_encryption_regression.log", "w").write("\n".join(out) + "\n")
        return r.returncode
    finally:
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=5)
        except Exception: srv.kill()
        log.close(); shutil.rmtree(tmp, ignore_errors=True)

if __name__ == "__main__": sys.exit(main())
