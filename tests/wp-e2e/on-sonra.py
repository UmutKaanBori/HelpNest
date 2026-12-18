"""Final rapor (eklenti seti Prompt 10): docs/eklenti-baslangic.md'deki 10 mesajı demo WooCommerce sitesinde yeniden dener.
Mesaj 1-9: müşteri olarak sitedeki sohbet widget'ında (her mesaj yeni sohbet). Mesaj 10: sahip, HelpNest → İçgörüler ekranı.
Çıktı: docs/on-sonra-10-mesaj.json (ham cevaplar ve süreler). Değerlendirme (doğru/yanlış) elle verilir, rapora yazılır.
"""
import json, re, sys, time
from pathlib import Path
from playwright.sync_api import sync_playwright
WP = "http://127.0.0.1:8090"
acc = dict(l.split("=", 1) for l in Path(".test-runs/wp-demo-hesaplar.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
email = acc["musteri2"].split(" ")[0]; pw = re.search(r"sifre=(\S+)", acc["musteri2"]).group(1)
adm = re.search(r"sifre=(\S+)", acc["wordpress_yonetici"]).group(1)
msgs = ["salata için ne alayım", "çocuklar için tatlı bir meyve", "domates alırsam yanına ne önerirsin", "kargo hangi günler geliyor", "hakkınızda bilgi verir misiniz",
        "elmalar ezik geldi", "iade fotoğrafını nereden yüklerim", "mercimek çorbası için ne lazım", "muz kaç para"]
res = []
with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1366, "height": 900}); page = ctx.new_page()
    page.goto(WP + "/wp-login.php"); page.fill("#user_login", email); page.fill("#user_pass", pw); page.click("#wp-submit")
    page.wait_for_load_state()
    for i, m in enumerate(msgs, 1):
        page.goto(WP + "/"); page.click("button[aria-label='Destek sohbetini aç']")
        fr = page.frame_locator("iframe[src*='embed.html']")
        n = fr.locator("#msgs > *").count(); t0 = time.time()
        fr.locator("#q").fill(m); fr.locator("#f button").click()
        fr.locator("#msgs > *").nth(n + 1).wait_for(timeout=60000)
        page.wait_for_timeout(800)  # kart/form/öneri bileşenleri gelsin
        ms = round((time.time() - t0) * 1000 - 800)
        texts = fr.locator("#msgs").inner_text()
        extra = []
        if fr.locator("#shop.open").count(): extra.append("ürün kartları: " + " | ".join(t.replace("\n", " ") for t in fr.locator("#shop .p").all_inner_texts()[:4]))
        if fr.locator("#ret.open").count(): extra.append("iade formu açıldı")
        links = [a.get_attribute("href") for a in fr.locator("#msgs a").all()]
        res.append({"no": i, "mesaj": m, "cevap": texts.strip()[-600:], "ek": extra, "kaynak_linkleri": links, "ms": ms})
        print(i, m, ms, "ms", "|", texts.strip()[-160:].replace("\n", " / "), extra[:1], flush=True)
    # 10: sahip
    ctx.clear_cookies(); page.goto(WP + "/wp-login.php"); page.fill("#user_login", "admin"); page.fill("#user_pass", adm); page.click("#wp-submit")
    page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    t0 = time.time(); page.goto(WP + "/wp-admin/admin.php?page=helpnest-insights"); page.wait_for_selector("#hn-summary", timeout=120000)
    page.wait_for_timeout(800); ms = round((time.time() - t0) * 1000 - 800)
    body = page.locator("#helpnest-insights").inner_text()
    res.append({"no": 10, "mesaj": "bu hafta en çok ne soruldu (panel, mağaza sahibi)", "cevap": body.strip()[:900], "ek": [], "kaynak_linkleri": [], "ms": ms})
    print(10, ms, "ms", body.strip()[:300].replace("\n", " / "))
    b.close()
Path("docs/on-sonra-10-mesaj.json").write_text(json.dumps({"aciklama": "docs/eklenti-baslangic.md'deki 10 mesajın demo WooCommerce sitesinde (sentetik veri, LLM kapalı) yeniden denenmesi. tests/wp-e2e/on-sonra.py",
    "tarih": time.strftime("%Y-%m-%d %H:%M"), "sonuclar": res}, ensure_ascii=False, indent=2), encoding="utf-8")
