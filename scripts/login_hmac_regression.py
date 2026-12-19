#!/usr/bin/env python3
"""Regression for opt-in trusted HTTP login HMAC mode (WUWA_LOGIN_SECRET)."""
import hashlib, hmac, json, os, pathlib, shutil, signal, subprocess, sys, tempfile, time, urllib.parse, urllib.request
ROOT = pathlib.Path(__file__).resolve().parent.parent
HTTP_PORT, KCP_PORT, SECRET = "15593", "13293", "round2-test-secret"

def get(url):
    try:
        with urllib.request.urlopen(url, timeout=2) as r: return r.status, json.loads(r.read().decode())
    except urllib.error.HTTPError as e: return e.code, json.loads(e.read().decode())

def login(q):
    return get(f"http://127.0.0.1:{HTTP_PORT}/api/login?" + urllib.parse.urlencode(q))[1]

def sign(uid, ts, nonce):
    return hmac.new(SECRET.encode(), f"{uid}|{ts}|{nonce}".encode(), hashlib.sha256).hexdigest()

def main():
    tmp = pathlib.Path(tempfile.mkdtemp(prefix="wuwa_hmac_")); players = tmp / "players"; players.mkdir()
    env = os.environ.copy(); env.update({
        "WUWA_ROOT": str(ROOT), "WUWA_PLAYERS_DIR": str(players), "WUWA_KCP_PORT": KCP_PORT, "WUWA_HTTP_PORT": HTTP_PORT,
        "WUWA_HTTPS": "0", "WUWA_HOST": "127.0.0.1", "WUWA_HTTP_BIND": "127.0.0.1", "WUWA_KCP_BIND": "127.0.0.1",
        "WUWA_LOGIN_SECRET": SECRET, "DOTNET_gcServer": "0", "DOTNET_GCHeapHardLimit": "0x40000000",
    })
    for k in ("WUWA_ENCRYPT_TYPE", "WUWA_DEV_MODE", "WUWA_DEV_TOKEN", "WUWA_NO_HTTP"): env.pop(k, None)
    pub = ROOT / "dist" / "linux-arm64" / "wuwa-server"
    cmd = [str(pub)] if pub.exists() else [shutil.which("dotnet") or "/root/.dotnet/dotnet", str(ROOT / "bin/Release/net9.0/wuwa-server.dll")]
    log = open("/tmp/wuwa_hmac_server.log", "w")
    srv = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
    ok = fail = 0
    def chk(n, c, e=""):
        nonlocal ok, fail
        if c: ok += 1; print("  ok   " + n + (("  " + e) if e else ""))
        else: fail += 1; print("  FAIL " + n + "  " + e)
    try:
        for _ in range(200):
            if srv.poll() is not None: break
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{HTTP_PORT}/api/ping", timeout=1) as r:
                    if r.status == 200: break
            except Exception: time.sleep(0.25)
        now = int(time.time())
        r = login({"userId": "alice"})
        chk("HMAC 模式缺少 ts/sign -> 401", r.get("code") == 401, json.dumps(r)[:80])
        r = login({"userId": "alice", "ts": now, "nonce": "nonce-0001", "sign": "00" * 32})
        chk("HMAC 模式错误签名 -> 401", r.get("code") == 401, json.dumps(r)[:80])
        r = login({"userId": "alice", "ts": now, "nonce": "short", "sign": sign("alice", now, "short")})
        chk("HMAC 模式 nonce 长度不足 -> 401", r.get("code") == 401, json.dumps(r)[:80])
        r = login({"userId": "alice", "ts": now - 600, "nonce": "nonce-0002", "sign": sign("alice", now - 600, "nonce-0002")})
        chk("HMAC 模式过期时间戳 -> 401", r.get("code") == 401, json.dumps(r)[:80])
        n1 = "nonce-0003"
        r = login({"userId": "alice", "ts": now, "nonce": n1, "sign": sign("alice", now, n1)})
        chk("HMAC 模式正确签名 -> 200/token", r.get("code") == 0 and str(r.get("token", "")).startswith("palice-"), json.dumps(r)[:100])
        r = login({"userId": "alice", "ts": now, "nonce": n1, "sign": sign("alice", now, n1)})
        chk("HMAC 模式同 nonce 重放 -> 401", r.get("code") == 401, json.dumps(r)[:80])
        r = login({"userId": "alice", "userName": "Alice", "ts": now, "nonce": "nonce-0004", "sign": sign("bob", now, "nonce-0004")})
        chk("HMAC 模式 userId 被篡改 -> 401", r.get("code") == 401, json.dumps(r)[:80])
        r = login({"userId": "alice", "ts": now, "nonce": "nonce-0005", "sign": sign("alice", now, "nonce-0005")})
        chk("HMAC 模式新 nonce 可再次登录", r.get("code") == 0, json.dumps(r)[:80])
        print(f"\n[login-hmac] {ok} 通过 / {fail} 失败")
        return 0 if fail == 0 else 1
    finally:
        srv.send_signal(signal.SIGTERM)
        try: srv.wait(timeout=8)
        except Exception: srv.kill()
        log.close(); shutil.rmtree(tmp, ignore_errors=True)
if __name__ == "__main__": sys.exit(main())
