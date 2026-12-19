"""WordPress yönetim ekranları (HelpNest menüsü) uçtan uca: demo site + HelpNest (tools/wp-dev/demo/helpnest-baslat.ps1).
Genel bakış (satış özeti, asistanın katkısı), Kurulum (politika metni, öğrenilen kurallar, sayfalı ürün eşleştirme), Gelen kutusu ve
İade talepleri (sekmeler, tarihler, 20'li sayfa), Asistanı eğit (soru ekle/düzenle/sil), Modeller (NestLM anahtarı).
Asistanın katkısı: müşteri sohbetten sepete ekler, ardından aynı ürünü sipariş eder; satış özeti katkıyı veritabanından gösterir.
Ekran görüntüleri: .test-runs/yonetim/.
"""
import argparse, datetime, os, re, subprocess, sys
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090")
ap.add_argument("--out", default=".test-runs/yonetim")
ap.add_argument("--site-dir", default=str(Path.home() / "wp-helpnest" / "site"))
ap.add_argument("--php", default=str(Path.home() / "tools" / "php83" / "php.exe"))
a = ap.parse_args()
out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
acc = dict(l.split("=", 1) for l in Path(".test-runs/wp-demo-hesaplar.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
pw = lambda k: re.search(r"sifre=(\S+)", acc[k]).group(1)
cust_email, cust_pw, adm_pw = acc["musteri1"].split(" ")[0], pw("musteri1"), pw("wordpress_yonetici")
res = []
def check(ok, what): res.append(ok); print(("PASS " if ok else "FAIL ") + what, flush=True)
def wp(*args):
    r = subprocess.run([a.php, "-d", "zend_extension=opcache", "tools/wp-dev/wp-kur.php", a.site_dir, *args], capture_output=True, text=True, encoding="utf-8",
                       env={**os.environ, "HELPNEST_WP_URL": a.wp, "HELPNEST_MUSTERI": cust_email})
    if r.returncode: raise SystemExit("wp-kur " + " ".join(args) + ": " + r.stderr[-300:])
    return r.stdout.strip().splitlines()[-1]

with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1440, "height": 1000}); page = ctx.new_page()
    errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
    def login(user, pwd):
        ctx.clear_cookies(); page.goto(a.wp + "/wp-login.php"); page.fill("#user_login", user); page.fill("#user_pass", pwd); page.click("#wp-submit")
        page.wait_for_url(re.compile(r".*/wp-admin/.*|.*/my-account.*|.*/$"), timeout=60000)
    def admin(slug, sel):
        page.goto(a.wp + "/wp-admin/admin.php?page=" + slug); page.wait_for_selector(sel, timeout=120000); page.wait_for_timeout(400)
    def fetch(path, method="GET", data=None):
        return page.evaluate("([p, m, d]) => wp.apiFetch({ path: '/helpnest/v1/panel/' + p, method: m, data: d || undefined })", [path, method, data])
    today = datetime.date.today()
    def sales(days):  # farklı aralık = farklı önbellek anahtarı (özet 60 sn önbellekte)
        return fetch(f"api/sales/summary?from={(today - datetime.timedelta(days=days - 1)).isoformat()}&to={today.isoformat()}")

    # 1) Asistanın katkısı: önce ölçüm, sonra müşteri sohbetten sepete ekler ve aynı ürünü sipariş eder
    login("admin", adm_pw); admin("helpnest", "#helpnest-overview .helpnest-kpis")
    before = sales(7)["assistant"]["revenueKurus"]
    login(cust_email, cust_pw); page.goto(a.wp + "/")
    page.click("button[aria-label='Destek sohbetini aç']"); fr = page.frame_locator("iframe[src*='embed.html']"); fr.locator("#q").wait_for(timeout=30000)
    fr.locator("#q").fill("domates almak istiyorum"); fr.locator("#f button").click()
    fr.locator("#shop.open .p button").first.wait_for(timeout=60000)
    card = fr.locator("#shop .p").filter(has_text="Domates").first
    (card if card.count() else fr.locator("#shop .p").first).locator("button").click()
    fr.locator("#shop").filter(has_text="Sepete eklendi").wait_for(timeout=60000)
    cookie = next((c["value"] for c in ctx.cookies() if c["name"] == "helpnest_tickets"), "")
    check(re.fullmatch(r"[A-Za-z0-9_-]{16,64}", cookie or "") is not None, "adding to cart from the chat stores the conversation id in a first-party cookie (for guest attribution)")
    order = wp("new-order", "HN-DOMATES").split("=")[1]
    login("admin", adm_pw); admin("helpnest", "#helpnest-overview .helpnest-kpis")
    after = sales(8)
    check(after["assistant"]["revenueKurus"] > before, f"after a chat add-to-cart and an order the overview shows the assistant's contribution ({before} → {after['assistant']['revenueKurus']} kuruş, sipariş #{order})")

    # 2) Genel bakış
    t = page.locator("#helpnest-overview").inner_text()
    check(all(k in t for k in ["Ciro", "Sipariş", "Ortalama sepet", "Asistanın katkısı", "En çok satanlar", "Temsilci bekleyenler"]), "overview shows sales KPIs, top products, assistant contribution and support")
    check(page.locator("#helpnest-overview svg.helpnest-chart rect").count() == 30, "daily revenue chart has one bar per day (30 days)")
    page.screenshot(path=str(out / "1-genel-bakis.png"), full_page=True)
    page.click("[data-range='7']"); page.wait_for_function("() => document.querySelectorAll('#helpnest-overview svg.helpnest-chart rect').length === 7", timeout=60000)
    check(True, "period buttons switch the overview to the last 7 days")

    # 3) Kurulum: politika içeriği ve ürün eşleştirme
    admin("helpnest-setup", "#helpnest-policy-content h3")
    pc = page.locator("#helpnest-policy-content").inner_text()
    check("Yüklenen belgeler" in pc and "Asistanın uyguladığı kurallar" in pc and "Belgeden öğrenilen kurallar" in pc and page.locator("#hn-chunks details").count() > 0,
          "setup shows the uploaded policy, applied rules, learned rules and the policy text")
    page.locator("#hn-chunks details").first.click(); page.wait_for_timeout(200)
    check(len(page.locator("#hn-chunks details").first.locator(".helpnest-chunk-text").inner_text()) > 20, "a policy text chunk opens to its full text")
    page.fill("#hn-chunk-q", "kargo"); page.wait_for_timeout(300)
    check(page.locator("#hn-chunks details").count() > 0 and all("kargo" in x.lower() for x in page.locator("#hn-chunks details").all_inner_texts()), "policy text search filters chunks")
    page.wait_for_selector("#hn-classes select[data-id]", timeout=60000)
    n_rows = page.locator("#hn-classes tbody tr").count(); ct = page.locator("#helpnest-classes").inner_text()
    check(n_rows <= 20 and "tanır" in ct and "kapsam dışı" in ct, f"product mapping explains what it is and shows at most 20 products per page ({n_rows})")
    total = int(re.search(r"(\d+) ürünün", ct).group(1))
    if total > 20:
        first = page.locator("#hn-classes tbody tr td").first.inner_text()
        page.locator("#hn-classes [data-page]").filter(has_text="Sonraki").click(); page.wait_for_timeout(200)
        check(page.locator("#hn-classes tbody tr td").first.inner_text() != first, f"product mapping has a next page ({total} products)")
    page.screenshot(path=str(out / "2-kurulum.png"), full_page=True)

    # 4) Gelen kutusu
    admin("helpnest-inbox", "#helpnest-inbox .helpnest-tabs")
    rows = page.locator("#helpnest-inbox .helpnest-list tbody tr").count()
    lt = page.locator("#helpnest-inbox .helpnest-list").inner_text()
    check(rows <= 20 and "Son hareket" in lt and bool(re.search(r"\d\d\.\d\d\.\d{4} \d\d:\d\d", lt)), f"inbox lists at most 20 conversations per page with dates ({rows} rows)")
    page.locator("#helpnest-inbox [data-t]").first.click(); page.wait_for_selector("#helpnest-inbox .helpnest-detail .helpnest-msg-row time", timeout=30000)
    check("Başladı" in page.locator("#helpnest-inbox .helpnest-detail").inner_text(), "conversation detail shows start time and message times")
    page.locator("#helpnest-inbox [data-tab='resolved']").click(); page.wait_for_timeout(200)
    check(all("Çözüldü" in r for r in page.locator("#helpnest-inbox .helpnest-list tbody tr").all_inner_texts()) or page.locator("#helpnest-inbox .helpnest-list tbody tr td[colspan]").count() == 1, "status tab filters the inbox")
    page.fill("#hn-inbox-search input[name=q]", "domates"); page.click("#hn-inbox-search button"); page.wait_for_timeout(1500)
    check("Aramayı temizle" in page.locator("#helpnest-inbox .helpnest-list").inner_text(), "inbox search runs on the server and can be cleared")
    page.screenshot(path=str(out / "3-gelen-kutusu.png"), full_page=True)

    # 5) İade talepleri
    admin("helpnest-returns", "#helpnest-returns .helpnest-tabs")
    rt = page.locator("#helpnest-returns .helpnest-list").inner_text()
    check(page.locator("#helpnest-returns .helpnest-list tbody tr").count() <= 20 and "Talep tarihi" in rt, "returns list has tabs, request dates and at most 20 rows per page")
    if page.locator("#helpnest-returns [data-r]").count():
        page.locator("#helpnest-returns [data-r]").first.click(); page.wait_for_selector("#helpnest-returns .helpnest-timeline", timeout=30000)
        check("Talep açıldı" in page.locator(".helpnest-detail").inner_text(), "return detail shows a dated timeline")
    page.screenshot(path=str(out / "4-iadeler.png"), full_page=True)

    # 6) Asistanı eğit: + Soru ekle, düzenle, sil
    admin("helpnest-train", "#hn-faqs [data-add]")
    q = "Hafta sonu teslimat var mı (yönetim testi)?"
    page.click("#hn-faqs [data-add]"); page.fill("#hn-faqs input[name=question]", q); page.fill("#hn-faqs textarea[name=answer]", "Cumartesi teslimat yapıyoruz, pazar yok.")
    page.click("#hn-faqs form button.button-primary"); page.wait_for_function("q => document.querySelector('#hn-faqs table').innerText.includes(q)", arg=q, timeout=60000)
    check("Sizin eklediğiniz" in page.locator("#hn-faqs tr", has_text=q).inner_text(), "a custom question and answer is added and listed")
    page.locator("#hn-faqs tr", has_text=q).locator("[data-edit]").click()
    page.fill("#hn-faqs form textarea[name=answer]", "Cumartesi 10-16 arası teslimat yapıyoruz, pazar yok."); page.click("#hn-faqs form button.button-primary")
    page.wait_for_function("() => document.querySelector('#hn-faqs table').innerText.includes('10-16')", timeout=60000)
    check(True, "the question's answer can be edited")
    page.screenshot(path=str(out / "5-egit.png"), full_page=True)
    page.once("dialog", lambda d: d.accept()); page.locator("#hn-faqs tr", has_text=q).locator("[data-del]").click()
    page.wait_for_function("q => !document.querySelector('#hn-faqs table').innerText.includes(q)", arg=q, timeout=60000)
    check(True, "the question can be deleted (through the WordPress proxy, DELETE)")
    check("cevaplayamadığı" in page.locator("#hn-clusters").inner_text(), "unanswered-question groups are explained")

    # 7) Modeller: NestLM anahtarı
    admin("helpnest-models", "#hn-llm-card")
    start = fetch("api/llm-settings")["enabled"]
    page.locator("#hn-llm-card .helpnest-switch").click(); page.wait_for_function("e => document.querySelector('#hn-llm-msg')?.textContent.includes(e ? 'kapatıldı' : 'açıldı')", arg=start, timeout=30000)
    mid = fetch("api/llm-settings")
    check(mid["enabled"] == (not start) and mid["storeSetting"], f"the NestLM switch saves the store setting ({start} → {mid['enabled']})")
    page.screenshot(path=str(out / "6-modeller.png"), full_page=True)
    page.locator("#hn-llm-card .helpnest-switch").click(); page.wait_for_function("e => document.querySelector('#hn-llm-msg')?.textContent.includes(e ? 'açıldı' : 'kapatıldı')", arg=start, timeout=30000)
    check(fetch("api/llm-settings")["enabled"] == start, "the switch restores the previous setting")
    mt = page.locator("#helpnest-models").inner_text()
    check(page.locator("#helpnest-models tbody tr").count() <= 10 and "Niyet modeli" in mt and "kullanımda" in mt, "models page lists a concise table with what each model does and whether it is used")
    check(not errors, f"no JavaScript errors ({errors[:2]})")
    b.close()
print(("SUCCESS" if all(res) else "FAILED") + f": {sum(res)}/{len(res)}")
sys.exit(0 if all(res) else 1)
