"""Demo kurulumunda modelleri hazırlar: mağaza siparişleriyle "birlikte alınanlar" yeniden eğitimi (gölge mod kuralıyla), talep ve yorum modellerinin
kayıt defterinde doğrulanması. Kullanım: python tools/wp-dev/demo/modeller.py [--hn URL] [--accounts dosya]
"""
import argparse, json, re, sys, time, urllib.request
from pathlib import Path

ap = argparse.ArgumentParser(); ap.add_argument("--hn", default="http://127.0.0.1:5095"); ap.add_argument("--accounts", default=".test-runs/wp-demo-hesaplar.txt"); a = ap.parse_args()
m = re.search(r"helpnest_sahip=(\S+) sifre=(\S+)", Path(a.accounts).read_text(encoding="utf-8"))
def call(method, path, body=None, tok=None):
    req = urllib.request.Request(a.hn + path, method=method, data=None if body is None else json.dumps(body).encode(), headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + tok} if tok else {})})
    with urllib.request.urlopen(req, timeout=120) as r: return json.loads(r.read() or b"{}")
tok = call("POST", "/api/auth/login", {"username": m.group(1), "password": m.group(2)})["token"]
call("POST", "/api/recommend/retrain", {}, tok)
t0 = time.time()
while time.time() - t0 < 600:
    time.sleep(3); st = call("GET", "/api/recommend/models", None, tok)
    if (st.get("training") or {}).get("state") in ("bitti", "hata"): break
tr = st.get("training") or {}
print("öneri modeli:", tr.get("state"), tr.get("result") or tr.get("error"), f"({time.time() - t0:.0f} sn)")
sys.exit(0 if tr.get("state") == "bitti" else 1)
