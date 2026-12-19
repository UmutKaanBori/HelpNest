"""Sohbet düzeltmeleri (prompt-seti-3, Prompt 01): 8 cümleyi mağazanın gerçek sohbet penceresinden sorar, cevabı ve NestLM sayaçlarını (/health → llm.stats) kaydeder.
Ön koşul: demo site (tools/wp-dev/demo-kur.ps1) ve HelpNest ayakta (tools/wp-dev/demo/helpnest-baslat.ps1 [-Llm cascade+rephrase]).
1-5 ve 7 misafir olarak, 6 ve 8 musteri1 olarak. Çıktı: --out dosyası (JSON) ve ekrana tablo. Şifreler yalnızca betik içinde okunur, yazdırılmaz.
"""
import argparse, json, re, sys, time
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090")
ap.add_argument("--hn", default="http://127.0.0.1:5095")
ap.add_argument("--out", default=".test-runs/sohbet.json")
ap.add_argument("--label", default="")
a = ap.parse_args()
acc = dict(l.split("=", 1) for l in Path(".test-runs/wp-demo-hesaplar.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
email = acc["musteri1"].split(" ")[0]; pw = re.search(r"sifre=(\S+)", acc["musteri1"]).group(1)
CASES = [
    (1, "guest", "ürün ezik gelirse ne yapmalıyım"),
    (2, "guest", "akşama misafir gelcek ne alsam"),
    (3, "guest", "domatesleriniz taze mi bugün"),
    (4, "guest", "kargo kaç günde gelir"),
    (5, "guest", "hangi saatlerde teslimat yapıyorsunuz"),
    (6, "user", "iade talebim var"),
    (7, "guest", "hangi saatlerde teslimat yapıyorsunuz"),
    (8, "user", "adresimi değiştirebilir miyim"),
]
res = []
with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1366, "height": 900}); page = ctx.new_page()
    errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
    def stats():
        h = page.request.get(a.hn + "/health").json().get("llm", {})
        return h.get("mode"), h.get("stats", {})
    def login():
        ctx.clear_cookies(); page.goto(a.wp + "/wp-login.php"); page.fill("#user_login", email); page.fill("#user_pass", pw); page.click("#wp-submit"); page.wait_for_load_state()
    who = None
    for no, role, msg in CASES:
        if role != who:
            if role == "user": login()
            else: ctx.clear_cookies()
            who = role
        page.goto(a.wp + "/"); page.click("button[aria-label='Destek sohbetini aç']")
        fr = page.frame_locator("iframe[src*='embed.html']")
        mode, s0 = stats(); n = fr.locator("#msgs > *").count(); t0 = time.time()
        fr.locator("#q").fill(msg); fr.locator("#f button").click()
        fr.locator("#msgs > *").nth(n + 1).wait_for(timeout=90000); page.wait_for_timeout(1200)
        ms = round((time.time() - t0) * 1000 - 1200)
        _, s1 = stats()
        text = fr.locator("#msgs").inner_text()
        bot = text.split(msg)[-1].strip()
        cards = [t.replace("\n", " ") for t in fr.locator("#shop .p").all_inner_texts()[:4]] if fr.locator("#shop.open").count() else []
        d = {k: s1.get(k, 0) - s0.get(k, 0) for k in set(s1) | set(s0) if s1.get(k, 0) != s0.get(k, 0)}
        res.append({"no": no, "rol": role, "mesaj": msg, "cevap": bot, "kartlar": cards, "iade_formu": bool(fr.locator("#ret.open").count()), "ms": ms, "llm_mod": mode, "llm_sayac_farki": d,
                    "kaynak_linkleri": [x.get_attribute("href") for x in fr.locator("#msgs a").all()]})
        print(no, role, "|", msg, "→", bot.replace("\n", " / ")[:260], "| form:", res[-1]["iade_formu"], "| llm:", d, flush=True)
    b.close()
Path(a.out).write_text(json.dumps({"etiket": a.label, "tarih": time.strftime("%Y-%m-%d %H:%M"), "js_hatasi": errors[:3], "sonuclar": res}, ensure_ascii=False, indent=2), encoding="utf-8")
sys.exit(1 if errors else 0)
