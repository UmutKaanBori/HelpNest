"""Prompt 05: site haritası tarayıcısını demo mağazada (HelpNest mağaza portu) çalıştırır. Yeni bir mağaza hesabı açar,
POST /api/site-knowledge/crawl ile taramayı başlatır, sonucu bekler ve "Asistanı sına" ile kaynaklı cevabı denetler.
Ön koşul: HelpNest Development'ta, HELPNEST_CRAWL_ALLOW=127.0.0.1:8010 ile çalışıyor.
"""
import json, sys, time, uuid, urllib.request

ADMIN, SHOP = "http://127.0.0.1:5095", "http://127.0.0.1:8010"
results = []
def check(ok, what):
    results.append((ok, what)); print(("PASS " if ok else "FAIL ") + what, flush=True)
def call(method, path, body=None, token=None):
    req = urllib.request.Request(ADMIN + path, method=method, data=None if body is None else json.dumps(body).encode(),
                                 headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + token} if token else {})})
    try:
        with urllib.request.urlopen(req, timeout=60) as r: return r.status, json.loads(r.read() or b"{}")
    except urllib.error.HTTPError as e: return e.code, json.loads(e.read() or b"{}")

s, reg = call("POST", "/api/auth/register", {"fullName": "Tarayıcı Sahibi", "storeName": "Tarayıcı Manav", "username": "crawl-" + uuid.uuid4().hex[:8], "password": "crawl-password-123"})
tok = reg.get("token")
check(s == 200 and tok, "owner account created")
s, _ = call("POST", "/api/site-knowledge/crawl", {"url": "http://127.0.0.1:8011/"}, tok)
time.sleep(2)
st = call("GET", "/api/site-knowledge", None, tok)[1].get("crawl") or {}
check(st.get("state") == "hata" or st.get("learned", 0) == 0, f"a local address outside the development allow-list is refused ({st.get('state')}: {str(st.get('error') or st.get('skipped'))[:90]})")
s, _ = call("POST", "/api/site-knowledge/crawl", {"url": SHOP + "/"}, tok)
check(s == 202, "crawl of the demo shop accepted")
for _ in range(90):
    d = call("GET", "/api/site-knowledge", None, tok)[1]
    if (d.get("crawl") or {}).get("state") in ("bitti", "hata"): break
    time.sleep(1)
c = d.get("crawl") or {}
reasons = {x["url"].replace(SHOP, ""): x["reason"] for x in c.get("skipped", [])}
check(c.get("state") == "bitti" and c.get("learned", 0) >= 9, f"demo shop crawled with robots.txt and sitemap ({c.get('pages')} pages, {c.get('learned')} learned)")
pages = {p["url"].replace(SHOP, ""): p["status"] for p in d["pages"]}
check(pages.get("/sayfa/ic-not") == "noindex", "the noindex page is recorded but not learned")
check(not any(u.startswith(("/sepet", "/odeme", "/hesabim")) for u in pages), "cart/checkout/account paths are not in the learned list")
time.sleep(3)
s, a = call("POST", "/api/site-knowledge/test", {"question": "Pazar günü teslimat var mı?"}, tok)
src = (a.get("sources") or [{}])[0]
check(a.get("answered") and "pazar günü teslimat yapılmaz" in a.get("text", "") and src.get("url", "").startswith(SHOP + "/sayfa/kargo-ve-teslimat"),
      f"answer from the crawled page cites {src.get('url')}")
failed = [w for ok, w in results if not ok]
print(f"{'SUCCESS' if not failed else 'FAILED'}: {len(results) - len(failed)}/{len(results)}")
sys.exit(1 if failed else 0)
