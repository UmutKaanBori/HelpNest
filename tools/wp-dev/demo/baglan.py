"""Demo kurulumunda HelpNest'e tek tıkla bağlanmayı BETİKLE tamamlar (Playwright + Edge): HelpNest mağaza sahibi hesabı açılır, WordPress yöneticisi
olarak bağlanılır, politika PDF'i yüklenir, widget açılır, ürün–model sınıfı eşleştirmesi onaylanır ve "Siteyi öğren" çalıştırılır.
Şifreler rastgele üretilir ve yalnızca git dışındaki .test-runs/wp-demo-hesaplar.txt dosyasına yazılır.
Kullanım: python tools/wp-dev/demo/baglan.py [--wp URL] [--hn URL]
"""
import argparse, json, re, sys, time, urllib.request, uuid
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090"); ap.add_argument("--hn", default="http://127.0.0.1:5095")
ap.add_argument("--accounts", default=".test-runs/wp-demo-hesaplar.txt"); ap.add_argument("--level", default="return_request")
ap.add_argument("--owner-user", default=""); ap.add_argument("--owner-pass", default="")  # boşsa rastgele
a = ap.parse_args()
creds = dict(l.split("=", 1) for l in Path(".test-runs/wp-admin.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
owner_user = a.owner_user or "manav-" + uuid.uuid4().hex[:6]
owner_pass = a.owner_pass or "demo-" + uuid.uuid4().hex[:12]
urllib.request.urlopen(urllib.request.Request(a.hn + "/api/auth/register", data=json.dumps({"fullName": "Demo Mağaza Sahibi", "storeName": "Manavınız (örnek)", "username": owner_user, "password": owner_pass}).encode(), headers={"Content-Type": "application/json"})).read()
with open(a.accounts, "a", encoding="utf-8") as f:
    f.write(f"helpnest_sahip={owner_user} sifre={owner_pass}\nwordpress_yonetici=admin sifre={creds['sifre']}\n")
pdf = urllib.request.urlopen(a.hn + "/api/policies/sample-pdf?store=Manavınız".replace("ı", "%C4%B1")).read()
Path(".test-runs/demo-politika.pdf").write_bytes(pdf)
with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1366, "height": 900}); page = ctx.new_page()
    page.goto(a.wp + "/wp-login.php"); page.fill("#user_login", creds["kullanici"]); page.fill("#user_pass", creds["sifre"]); page.click("#wp-submit")
    page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-setup")
    page.fill("#helpnest-server", a.hn); page.select_option("#helpnest-level", a.level)
    page.get_by_role("button", name="HelpNest'e bağlan").click()
    page.wait_for_url(re.compile(re.escape(a.hn) + r"/baglan/woocommerce.*"))
    page.fill("#l-user", owner_user); page.fill("#l-pass", owner_pass); page.click("#login-form button[type=submit]")
    page.wait_for_selector("#consent:not(.hidden)"); page.click("#approve")
    page.wait_for_url(re.compile(re.escape(a.wp) + r"/wp-admin/admin\.php\?page=helpnest.*"))
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-setup")
    page.wait_for_selector("#helpnest-setup-status table")
    page.set_input_files("#helpnest-pdf-form input[type=file]", ".test-runs/demo-politika.pdf"); page.click("#helpnest-pdf-form button[type=submit]")
    page.wait_for_function("() => document.querySelector('#helpnest-setup-status').innerText.includes('HN-')", timeout=90000)
    page.fill("#helpnest-widget-form input[name=greeting]", "Merhaba, Manavınız destek asistanı burada. Kargo, iade ve ürünler hakkında sorabilirsiniz.")
    page.click("#helpnest-widget-form button[type=submit]")
    page.wait_for_function("() => document.querySelector('#helpnest-widget-form .helpnest-msg').textContent.includes('Kaydedildi')")
    page.check("input[name=enabled]"); page.click(".helpnest-inline input[type=submit]"); page.wait_for_url(re.compile(r".*helpnest_notice=saved.*"))
    page.wait_for_selector("#hn-classes select[data-id]", timeout=90000)
    page.click("#hn-classes button[type=submit]"); page.wait_for_function("() => document.querySelector('#hn-classes .helpnest-msg')?.textContent.includes('Kaydedildi')", timeout=60000)
    page.wait_for_selector("#hn-learn-run", timeout=60000); t0 = time.time(); page.click("#hn-learn-run")
    page.wait_for_function("() => /sayfa;/.test(document.querySelector('#hn-learn-msg')?.textContent || '')", timeout=180000)
    print("bağlandı; siteyi öğrenme:", page.locator("#hn-learn-msg").inner_text(), f"({time.time() - t0:.1f} sn)")
    b.close()
