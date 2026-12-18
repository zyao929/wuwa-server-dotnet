#!/usr/bin/env python3
"""Production-mode mail-system regression (h5n=2 AES, HTTP admin send, full client contract checks)."""
import json, os, shutil, signal, subprocess, sys, tempfile, time, urllib.request, pathlib
ROOT = pathlib.Path(__file__).resolve().parent.parent
NODE_SRC = os.environ.get("WUWA_NODE_REF", str(ROOT / "tools" / "node_ref_client"))
HTTP_PORT, KCP_PORT = "15580", "13280"
ADMIN = "mail-regression-token"

def player(pid, account, name, items):
    return {
        "playerId": pid, "accountId": account, "name": name, "sex": 0, "level": 1, "exp": 0, "worldLevel": 1,
        "createdAt": 1, "lastLoginAt": 0, "sceneId": 8, "pos": {"x": 0, "y": 0, "z": 0}, "rot": 0, "currency": {"1": 0, "2": 0},
        "items": items,
        "roles": {"1402": {"roleId": 1402, "level": 1, "exp": 0, "breach": 0, "chain": 0, "skillTree": {}, "skills": {}, "favor": {}}},
        "weapons": {}, "phantoms": [], "gacha": {"pity5": 0, "pity4": 0, "guaranteed": False, "total": 0, "history": [], "byPool": {}},
        "quests": {}, "activities": {},
    }

def main():
    tmp = pathlib.Path(tempfile.mkdtemp(prefix="wuwa_mail_")); players = tmp / "players"; players.mkdir()
    (players / "100000001.json").write_text(json.dumps(player(100000001, "mailuser", "MailUser", {
        "50001": {"count": 100, "uniqId": 1, "endTime": 0}, "2": {"count": 20000, "uniqId": 2, "endTime": 0},
        "41100011": {"count": 999, "uniqId": 3, "endTime": 0},
    }), ensure_ascii=False, indent=1))
    (players / "100000002.json").write_text(json.dumps(player(100000002, "otheruser", "OtherUser", {
        "2": {"count": 1000, "uniqId": 4, "endTime": 0},
    }), ensure_ascii=False, indent=1))
    env = os.environ.copy()
    env.update({
        "WUWA_ROOT": str(ROOT), "WUWA_PLAYERS_DIR": str(players), "WUWA_KCP_PORT": KCP_PORT, "WUWA_HTTP_PORT": HTTP_PORT,
        "WUWA_HTTPS": "0", "WUWA_HOST": "127.0.0.1", "WUWA_HTTP_BIND": "127.0.0.1", "WUWA_KCP_BIND": "127.0.0.1",
        "WUWA_ADMIN_TOKEN": ADMIN, "WUWA_PROTO": str(ROOT / "ProtocolData/protocol_final.proto"),
        "WUWA_MESSAGES": str(ROOT / "ProtocolData/protocol_final.tsv"), "NODE_SRC": NODE_SRC, "PROJECT_ROOT": str(ROOT),
        "KCP_PORT": KCP_PORT, "HTTP_PORT": HTTP_PORT, "ADMIN_TOKEN": ADMIN,
        "DOTNET_gcServer": "0", "DOTNET_GCHeapHardLimit": "0x40000000",
    })
    for k in ("WUWA_ENCRYPT_TYPE", "WUWA_DEV_MODE", "WUWA_DEV_TOKEN", "WUWA_QUIET", "WUWA_NO_HTTP"): env.pop(k, None)
    dotnet_bin = shutil.which("dotnet") or "/root/.dotnet/dotnet"
    pub = ROOT / "dist" / "linux-arm64" / "wuwa-server"
    cmd = [str(pub)] if pub.exists() else [dotnet_bin, str(ROOT / "bin/Release/net9.0/wuwa-server.dll")]
    log = open("/tmp/wuwa_mail_server.log", "w")
    srv = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
    try:
        for _ in range(160):
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{HTTP_PORT}/api/ping", timeout=1) as r:
                    if r.status == 200: break
            except Exception: time.sleep(0.25)
        else:
            print("server not ready"); print(open("/tmp/wuwa_mail_server.log").read()[-3000:]); return 2
        r = subprocess.run(["node", str(ROOT / "scripts/mail_check.js")], env=env, capture_output=True, text=True, timeout=150)
        lines = (r.stdout + r.stderr).splitlines()
        print("\n".join(lines[-80:]))
        open("/tmp/wuwa_mail_regression.log", "w").write("\n".join(lines) + "\n")
        rc = r.returncode
        # phase 2: restart with fast expiry sweep (300ms) and verify 29079 push
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=8)
        except Exception: srv.kill()
        env["WUWA_MAIL_SWEEP_MS"] = "300"
        log.close(); log = open("/tmp/wuwa_mail_server.log", "a")
        srv = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
        for _ in range(160):
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{HTTP_PORT}/api/ping", timeout=1) as rr:
                    if rr.status == 200: break
            except Exception: time.sleep(0.25)
        r2 = subprocess.run(["node", str(ROOT / "scripts/mail_sweep_check.js")], env=env, capture_output=True, text=True, timeout=60)
        lines2 = (r2.stdout + r2.stderr).splitlines()
        print("\n".join(lines2[-20:]))
        open("/tmp/wuwa_mail_regression.log", "a").write("\n".join(lines2) + "\n")
        # verify persistence in the save file
        saved = json.loads((players / "100000001.json").read_text())
        mails = saved.get("mails") or []
        print(f"  saved mails={len(mails)} states={[m.get('state') for m in mails[:6]]}")
        return rc or r2.returncode
    finally:
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=8)
        except Exception: srv.kill()
        log.close(); shutil.rmtree(tmp, ignore_errors=True)

if __name__ == "__main__": sys.exit(main())
