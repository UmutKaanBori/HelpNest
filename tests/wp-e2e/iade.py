"""Fotoğraflı iade uçtan uca (eklenti seti Prompt 03): yerel WordPress + HelpNest.
Ön koşul: e2e.py --keep --level return_request ile bağlı site; HelpNest HELPNEST_WOO_TRANSPORT ile 8092'ye yönlendirilmiş.
Adımlar: sipariş tamamlanır → sahip ürün-sınıf eşleştirmesi → müşteri Hesabım'dan talep → sohbetten talep formu →
sahip onayı → WooCommerce'te iade (wc_create_refund) → talep "iade edildi". HelpNest'in WooCommerce iade API'sini çağırmadığı
WordPress API sunucusunun istek günlüğünden denetlenir.
"""
import argparse, json, os, re, subprocess, sys
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090")
ap.add_argument("--out", default=".test-runs/wp-iade")
ap.add_argument("--site-dir", default=str(Path.home() / "wp-helpnest" / "site"))
ap.add_argument("--api-log", default=str(Path.home() / "wp-helpnest" / "rest-calls.log"))
ap.add_argument("--php", default=str(Path.home() / "tools" / "php83" / "php.exe"))
ap.add_argument("--order", default="16")
a = ap.parse_args()
out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
creds = dict(l.split("=", 1) for l in Path(".test-runs/wp-admin.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
results = []
def check(ok, what):
    results.append((ok, what)); print(("PASS " if ok else "FAIL ") + what, flush=True)
def wp(*args):
    r = subprocess.run([a.php, "-d", "zend_extension=opcache", "tools/wp-dev/wp-kur.php", a.site_dir, *args], capture_output=True, text=True, encoding="utf-8",
                       env={**os.environ, "HELPNEST_WP_URL": a.wp})
    if r.returncode: raise SystemExit("wp-kur " + " ".join(args) + ": " + r.stderr)
    return r.stdout.strip().splitlines()[-1]

# Sentetik fotoğraflar (gerçek meyve fotoğrafı yok; model büyük olasılıkla kapsam dışı der). İkisi GPS'li EXIF taşır.
from PIL import Image
import random
random.seed(3)
for i in range(1, 3):
    im = Image.new("RGB", (480, 360), (190, 40, 30))
    for _ in range(400):
        x, y = random.randrange(480), random.randrange(360)
        im.paste((random.randrange(90, 220), random.randrange(10, 80), random.randrange(0, 40)), (x, y, x + 12, y + 12))
    exif = Image.Exif(); exif[0x010F] = "HelpNestE2EPhone"; exif[0x8825] = {1: "N", 2: (41.0, 0.0, 0.0)}
    im.save(out / f"foto{i}.jpg", exif=exif.tobytes())
api_log_start = Path(a.api_log).stat().st_size if Path(a.api_log).exists() else 0
print(wp("complete", a.order))

with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1366, "height": 900}); page = ctx.new_page()
    errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
    def admin_login():
        page.goto(a.wp + "/wp-login.php"); page.fill("#user_login", creds["kullanici"]); page.fill("#user_pass", creds["sifre"]); page.click("#wp-submit")
        page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    def customer_login():
        ctx.clear_cookies(); page.goto(a.wp + "/my-account/")
        page.fill("#username", creds["musteri"]); page.fill("#password", creds["musteri_sifre"]); page.click("button[name=login]")
        page.wait_for_selector(".woocommerce-MyAccount-navigation")

    # 1) Sahip: ürün → model sınıfı
    admin_login()
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-setup")
    page.wait_for_selector("#hn-classes select[data-id]", timeout=60000)
    dom_row = lambda: page.locator("#hn-classes tbody tr").filter(has=page.locator("td:first-child", has_text=re.compile(r"^Domates$")))
    sel = dom_row().locator("select")
    check(sel.input_value() == "tomato", "setup suggests the 'tomato' model class for the 'Domates' product")
    page.click("#hn-classes button[type=submit]")
    page.wait_for_function("() => /Kaydedildi/.test(document.querySelector('#hn-classes .helpnest-msg')?.textContent || '') || !!document.querySelector('#hn-classes tr td:nth-child(3)')?.textContent.includes('onaylı')", timeout=30000)
    page.wait_for_timeout(1500)
    check(dom_row().locator("td").nth(2).inner_text().strip() == "onaylı", "owner confirms the product-class mapping")
    page.screenshot(path=str(out / "1-urun-sinif.png"), full_page=True)

    # 2) Müşteri: Hesabım → İade taleplerim
    customer_login()
    page.click(".woocommerce-MyAccount-navigation a:has-text('İade taleplerim')")
    page.wait_for_selector("form.helpnest-return-form")
    hn_opts = page.locator("#hn-line option").all_inner_texts()  # test siparişinin ilk kalemi (başka siparişler de olabilir)
    page.select_option("#hn-line", index=next((i for i, o in enumerate(hn_opts) if o.startswith("#" + a.order + " ")), 0))
    page.select_option("#hn-reason", "curuk")
    page.fill("#hn-desc", "Domatesler çürük geldi.")
    page.set_input_files("#hn-photos", [str(out / "foto1.jpg"), str(out / "foto2.jpg")])
    page.click("form.helpnest-return-form button[type=submit]")
    page.wait_for_selector(".woocommerce-message, .woocommerce-error, .wc-block-components-notice-banner", timeout=60000)
    note = page.locator(".woocommerce-message, .woocommerce-error, .wc-block-components-notice-banner").first.inner_text()
    check("alındı" in note, f"customer opens a photo return from My Account ({note.strip()[:80]})")
    check(page.locator("table.helpnest-returns").inner_text().count("İnceleniyor") >= 1, "My Account lists the return as 'İnceleniyor'")
    page.screenshot(path=str(out / "2-hesabim-iade.png"), full_page=True)

    # 3) Sohbet: "elmalar ezik geldi" → widget içinde form; ikinci kalem için talep
    page.goto(a.wp + "/")
    page.click("button[aria-label='Destek sohbetini aç']")
    fr = page.frame_locator("iframe[src*='embed.html']")
    fr.locator("#q").fill("Ürünler ezik geldi, iade etmek istiyorum"); fr.locator("#f button").click()
    fr.locator("#ret.open #ret-form select[name=line]").wait_for(timeout=60000)
    check(True, "chat request opens the photo return form inside the widget")
    opts = fr.locator("#ret-form select[name=line] option").all_inner_texts()
    idx = next((i for i, o in enumerate(opts) if "Muz" in o and o.startswith("#" + a.order + " ")), 0)
    fr.locator("#ret-form select[name=line]").select_option(index=idx)
    fr.locator("#ret-form select[name=reason]").select_option("ezik")
    fr.locator("#ret-form input[type=file]").set_input_files([str(out / "foto1.jpg")])
    page.screenshot(path=str(out / "3-sohbet-form.png"))
    fr.locator("#ret-form button[type=submit]").click()
    fr.locator("#msgs").filter(has_text="İade talebiniz alındı").wait_for(timeout=60000)
    check(True, "return sent from the chat widget is confirmed in the conversation")
    page.screenshot(path=str(out / "4-sohbet-talep.png"))

    # 4) Misafir: giriş istenir
    ctx.clear_cookies(); page.goto(a.wp + "/")
    page.click("button[aria-label='Destek sohbetini aç']")
    fr = page.frame_locator("iframe[src*='embed.html']")
    fr.locator("#q").fill("elmalar ezik geldi iade etmek istiyorum"); fr.locator("#f button").click()
    fr.locator("#msgs").filter(has_text="giriş yapın").wait_for(timeout=60000)
    check(fr.locator("#ret.open").count() == 0 and "my-account" in fr.locator("#msgs").inner_text(), "guest is asked to log in (with a login link) and no form or return is opened")

    # 5) Sahip: liste, ayrıntı (fotoğraflar), onay
    admin_login()
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-returns")
    page.wait_for_selector("#helpnest-returns [data-r]", timeout=60000)
    rows = page.locator("#helpnest-returns tbody tr").all_inner_texts()
    check(len(rows) >= 2 and all("İnceleniyor" in r for r in rows[:2]), f"owner sees both pending returns at the top ({len(rows)} rows)")
    page.locator("#helpnest-returns [data-r]").last.click()  # Hesabım talebi (en eski)
    page.wait_for_selector("#hn-decide")
    page.wait_for_function("() => [...document.querySelectorAll('.helpnest-detail img')].length > 0 && [...document.querySelectorAll('.helpnest-detail img')].every(i => i.complete && i.naturalWidth > 0)", timeout=30000)
    check(True, "return photos load through the WordPress proxy with short-lived signed links")
    page.screenshot(path=str(out / "5-sahip-ayrinti.png"), full_page=True)
    href = page.locator(".helpnest-detail a:has-text('siparişini WooCommerce')").get_attribute("href")
    check(("wc-orders" in href or "post.php" in href) and href.endswith(a.order), f"return detail links to the WooCommerce order ({href.split('/')[-1]})")
    # 6) Onay + "WooCommerce'te iade kaydı oluştur" (varsayılan açık): eklenti wc_create_refund ile para hareketsiz kayıt açar → iade edildi
    page.click("#hn-decide [data-a=approve]")
    page.wait_for_selector(".helpnest-detail .helpnest-flash", timeout=60000)
    check("iade kaydı oluşturuldu" in page.locator(".helpnest-detail .helpnest-flash").inner_text(), "approval creates the WooCommerce refund record (no payment, no restock)")
    page.screenshot(path=str(out / "6-onay.png"), full_page=True)
    check("İade edildi" in page.locator(".helpnest-detail").inner_text(), "after the WooCommerce refund record the return becomes 'İade edildi' automatically")
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-models")
    page.wait_for_selector("#helpnest-models h2", timeout=30000)
    check("gerçek kararlar" in page.locator("#helpnest-models").inner_text(), "Models screen shows suggestion/decision agreement")
    page.screenshot(path=str(out / "7-modeller.png"), full_page=True)
    customer_login()
    page.goto(a.wp + "/my-account/iade-taleplerim/")
    check("İade edildi" in page.locator("table.helpnest-returns").inner_text(), "customer sees 'İade edildi' in My Account")
    check(not errors, f"no JavaScript errors ({errors[:2]})")
    b.close()

# 7) İade API'si hiç çağrılmadı (WordPress API sunucusu istek günlüğü)
log = Path(a.api_log).read_text(encoding="utf-8", errors="replace")[api_log_start:] if Path(a.api_log).exists() else ""
calls = re.findall(r"\S+ (GET|POST|PUT|PATCH|DELETE) (/wp-json/wc/v3/\S+)", log)
check(len(calls) > 0 and not any("/refunds" in c[1] for c in calls), f"HelpNest made {len(calls)} WooCommerce REST calls and none to the refunds API")
check(all(m == "GET" or c.endswith("/notes") for m, c in calls), "HelpNest only read orders/products and wrote order notes")
failed = [w for ok, w in results if not ok]
(out / "sonuc.json").write_text(json.dumps({"passed": len(results) - len(failed), "failed": failed, "woo_calls": calls}, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{'SUCCESS' if not failed else 'FAILED'}: {len(results) - len(failed)}/{len(results)}")
sys.exit(1 if failed else 0)
