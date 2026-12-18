"""Sunum bilgisayarı eşzamanlı yük ölçümü (eklenti seti Prompt 08, bölüm 5). NestLM (GGUF) bu bilgisayarda olmadığı için model HARİÇ ölçer.

Senaryo: 5 eşzamanlı sohbet (her biri 8 mesaj: politika ve ürün soruları) + 1 fotoğraflı iade analizi (görüntü modeli) aynı anda.
Önce soğuk başlangıç: sunucu yeni başlatıldıysa ilk sohbet isteği ve ilk görüntü analizi ayrı kaydedilir.
Örneklenenler (her saniye): bütün işlemlerin çalışma kümesi (RAM), toplam işlemci kullanımı, ekran kartı belleği ve kullanımı (nvidia-smi).
Kullanım: HelpNest Development'ta çalışırken: python tools/olcum/sunum_yuku.py [--hn http://127.0.0.1:5095] [--photo yol.jpg] [--out docs/sunum-olcum.json]
"""
import argparse, json, subprocess, sys, threading, time, urllib.request, uuid
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

ap = argparse.ArgumentParser()
ap.add_argument("--hn", default="http://127.0.0.1:5095")
ap.add_argument("--photo", default=".test-runs/wp-iade/foto1.jpg")
ap.add_argument("--out", default="docs/sunum-olcum.json")
ap.add_argument("--chats", type=int, default=5)
ap.add_argument("--messages", type=int, default=8)
a = ap.parse_args()

def call(method, path, body=None, token=None, raw=None, ctype="application/json", timeout=120):
    data = raw if raw is not None else (None if body is None else json.dumps(body).encode())
    req = urllib.request.Request(a.hn + path, method=method, data=data, headers={"Content-Type": ctype, **({"Authorization": "Bearer " + token} if token else {})})
    t0 = time.perf_counter()
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r: b = r.read(); return r.status, (json.loads(b) if b[:1] in b"{[" else b), (time.perf_counter() - t0) * 1000
    except urllib.error.HTTPError as e: return e.code, e.read(), (time.perf_counter() - t0) * 1000

def multipart(field, filename, data):
    b = "----hn" + uuid.uuid4().hex
    body = (f"--{b}\r\nContent-Disposition: form-data; name=\"{field}\"; filename=\"{filename}\"\r\nContent-Type: application/octet-stream\r\n\r\n").encode() + data + f"\r\n--{b}--\r\n".encode()
    return body, f"multipart/form-data; boundary={b}"

PS = r"""$p = Get-Process | ? { $_.ProcessName -match '^(HelpNest|dotnet|php|mysqld|msedge|llama-server)$' }
$cpu = (Get-Counter '\Processor(_Total)\% Processor Time' -ErrorAction SilentlyContinue).CounterSamples[0].CookedValue
[pscustomobject]@{ cpu = [math]::Round($cpu,1); ram_mb = [math]::Round(($p | Measure-Object WorkingSet64 -Sum).Sum/1MB); by = ($p | Group-Object ProcessName | % { @{ n = $_.Name; mb = [math]::Round(($_.Group | Measure-Object WorkingSet64 -Sum).Sum/1MB) } }) } | ConvertTo-Json -Compress"""
def sample():
    out = subprocess.run(["powershell", "-NoProfile", "-Command", PS], capture_output=True, text=True).stdout.strip()
    try: s = json.loads(out)
    except Exception: s = {}
    try:
        g = subprocess.run(["nvidia-smi", "--query-gpu=memory.used,memory.total,utilization.gpu", "--format=csv,noheader,nounits"], capture_output=True, text=True).stdout.strip().split(",")
        s["gpu_mb"], s["gpu_total_mb"], s["gpu_util"] = int(g[0]), int(g[1]), int(g[2])
    except Exception: pass
    return s

samples, stop = [], threading.Event()
def loop():
    while not stop.is_set():
        samples.append(sample()); stop.wait(1.0)

st, reg, _ = call("POST", "/api/auth/register", {"fullName": "Sunum Ölçümü", "storeName": "Sunum " + uuid.uuid4().hex[:5], "username": "sunum-" + uuid.uuid4().hex[:8], "password": "sunum-password-123"})
assert st == 200, reg
tok = reg["token"]
pdf = call("GET", "/api/policies/sample-pdf?store=Manav")[1]
body, ct = multipart("file", "politika.pdf", pdf)
st, up, up_ms = call("POST", "/api/policies/pdf", raw=body, ctype=ct, token=tok)
key = call("GET", "/api/auth/me", token=tok)[1]["store"]["widgetKey"]
time.sleep(5)   # indeksleme arka planda
photo = Path(a.photo).read_bytes() if Path(a.photo).exists() else None
msgs = ["İade süresi kaç gün?", "Kaç TL üzeri kargo ücretsiz?", "Domates var mı?", "Muz fiyatı ne kadar?", "Hangi ödeme yöntemleri var?", "Ürünü nasıl iade ederim?", "Elma stokta mı?", "Kargo ne kadar sürer?"][: a.messages]

baseline = sample()
th = threading.Thread(target=loop, daemon=True); th.start()
t_start = time.perf_counter()
cold_chat = call("POST", "/api/widget/start", {"key": key})
tid0 = cold_chat[1]["ticketId"]
first_chat = call("POST", "/api/widget/chat", {"key": key, "ticketId": tid0, "message": msgs[0]})[2]
first_photo = None
if photo:
    pb, pct = multipart("foto", "foto.jpg", photo)
    st, res, first_photo = call("POST", "/api/ml/vision/analyze", raw=pb, ctype=pct, token=tok)

def chat(i):
    tid = call("POST", "/api/widget/start", {"key": key})[1]["ticketId"]
    out = []
    for m in msgs:
        s, r, ms = call("POST", "/api/widget/chat", {"key": key, "ticketId": tid, "message": m}); out.append((s, ms))
    return out

photo_ms = []
def photo_loop():
    if not photo: return
    for _ in range(3):
        pb, pct = multipart("foto", "foto.jpg", photo)
        s, r, ms = call("POST", "/api/ml/vision/analyze", raw=pb, ctype=pct, token=tok); photo_ms.append((s, ms))

t0 = time.perf_counter()
with ThreadPoolExecutor(a.chats + 1) as ex:
    futs = [ex.submit(chat, i) for i in range(a.chats)]; pf = ex.submit(photo_loop)
    results = [f.result() for f in futs]; pf.result()
wall = time.perf_counter() - t0
stop.set(); th.join()
lat = sorted(ms for r in results for s, ms in r if s == 200)
errs = sum(1 for r in results for s, _ in r if s != 200) + sum(1 for s, _ in photo_ms if s != 200)
def pct(v, p): return round(v[min(len(v) - 1, int(len(v) * p))], 1) if v else None
peak = lambda k: max((s.get(k, 0) for s in samples), default=0)
res = {
    "note": "NestLM (GGUF) bu bilgisayarda yok: bu ölçüm dil modeli HARİÇTİR. Geliştirme dizüstü bilgisayarı, Debug derleme.",
    "scenario": {"concurrent_chats": a.chats, "messages_each": a.messages, "photo_returns": len(photo_ms), "wall_seconds": round(wall, 1)},
    "cold_start_ms": {"first_chat": round(first_chat, 1), "first_vision_analysis": round(first_photo, 1) if first_photo else None},
    "chat_latency_ms": {"n": len(lat), "p50": pct(lat, 0.5), "p95": pct(lat, 0.95), "max": round(lat[-1], 1) if lat else None},
    "vision_latency_ms": {"n": len(photo_ms), "values": [round(ms, 1) for _, ms in photo_ms]},
    "errors": errs,
    "baseline": baseline, "peak": {"ram_mb": peak("ram_mb"), "cpu_percent": peak("cpu"), "gpu_mb": peak("gpu_mb"), "gpu_util_percent": peak("gpu_util"), "gpu_total_mb": samples[0].get("gpu_total_mb") if samples else None},
    "processes_mb_at_peak": max(samples, key=lambda s: s.get("ram_mb", 0)).get("by") if samples else None,
}
Path(a.out).write_text(json.dumps(res, ensure_ascii=False, indent=1), encoding="utf-8")
print(json.dumps(res, ensure_ascii=False, indent=1))
sys.exit(1 if errs else 0)
