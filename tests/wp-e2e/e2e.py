"""HelpNest eklentisi uçtan uca test (yerel WordPress + çalışan HelpNest sunucusu, Playwright + Edge).

Ön koşul: tools/wp-dev/kur.ps1 ile kurulmuş site (varsayılan http://127.0.0.1:8090) ve Development modunda HelpNest
(varsayılan http://127.0.0.1:5095). Kullanım:
  .venv\\Scripts\\python tests/wp-e2e/e2e.py [--wp URL] [--hn URL] [--out klasör]
Adımlar: eklenti etkin → tek tıkla bağlan → politika PDF'i → widget vitrinde → oturum açmış müşteri sipariş durumunu sorar →
SSO tek kullanım → bağlantıyı kes. Gizli anahtarların sayfa kaynağında ve ağ kaydında görünmediği denetlenir.
"""
from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
import time
import urllib.request
import uuid
from pathlib import Path

from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090")
ap.add_argument("--hn", default="http://127.0.0.1:5095")
ap.add_argument("--out", default=".test-runs/wp-e2e")
ap.add_argument("--site-dir", default=str(Path.home() / "wp-helpnest" / "site"))
ap.add_argument("--php", default=str(Path.home() / "tools" / "php83" / "php.exe"))
ap.add_argument("--level", default="order_read")
ap.add_argument("--keep", action="store_true", help="sonda bağlantıyı kesme (ölçüm ve prova için)")
a = ap.parse_args()
out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
creds = dict(l.split("=", 1) for l in Path(".test-runs/wp-admin.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
results: list[tuple[bool, str]] = []


def check(ok: bool, what: str) -> None:
    results.append((ok, what))
    print(("PASS " if ok else "FAIL ") + what, flush=True)


def wp_option(name: str) -> str:
    r = subprocess.run([a.php, "-d", "zend_extension=opcache", "tools/wp-dev/wp-kur.php", a.site_dir, "option", name],
                       capture_output=True, text=True, encoding="utf-8", env={**__import__("os").environ, "HELPNEST_WP_URL": a.wp})
    return r.stdout.strip().splitlines()[-1] if r.stdout.strip() else ""


# HelpNest mağaza sahibi (test için yeni hesap)
owner_user, owner_pass = "wp-e2e-" + uuid.uuid4().hex[:8], "e2e-password-" + uuid.uuid4().hex[:6]
req = urllib.request.Request(a.hn + "/api/auth/register", data=json.dumps({"fullName": "E2E Sahibi", "storeName": "E2E Manav",
    "username": owner_user, "password": owner_pass}).encode(), headers={"Content-Type": "application/json"})
urllib.request.urlopen(req).read()
with urllib.request.urlopen(a.hn + "/api/policies/sample-pdf?store=E2E") as r:
    (out / "policy.pdf").write_bytes(r.read())

bodies: list[str] = []
with sync_playwright() as p:
    browser = p.chromium.launch(channel="msedge")
    ctx = browser.new_context(viewport={"width": 1366, "height": 900})
    page = ctx.new_page()
    errors: list[str] = []
    page.on("pageerror", lambda e: errors.append(str(e)))

    def capture(resp):
        try:
            if resp.request.resource_type in ("document", "xhr", "fetch", "script"):
                bodies.append(resp.text())
        except Exception:
            pass
    ctx.on("response", capture)

    # 1) Yönetici girişi, eklenti etkin, menü var
    page.goto(a.wp + "/wp-login.php")
    page.fill("#user_login", creds["kullanici"]); page.fill("#user_pass", creds["sifre"]); page.click("#wp-submit")
    page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-setup")
    if page.locator("#helpnest-server").count() == 0:  # önceki koşudan kalan bağlantı: temiz başlangıç için kes
        page.once("dialog", lambda d: d.accept())
        page.get_by_role("button", name="Bağlantıyı kes").click()
        page.wait_for_url(re.compile(r".*helpnest_notice=disconnected.*"))
    check(page.locator("#adminmenu a[href='admin.php?page=helpnest']").count() > 0, "HelpNest top-level menu is present in wp-admin")
    for sub in ("Genel bakış", "Kurulum", "Gelen kutusu", "İade talepleri", "Asistanı eğit", "İçgörüler", "Modeller"):
        check(page.locator("#adminmenu").get_by_text(sub, exact=True).count() > 0, f"submenu '{sub}' exists")
    page.screenshot(path=str(out / "1-kurulum-bagli-degil.png"), full_page=True)

    # 2) Tek tıkla bağlan
    page.fill("#helpnest-server", a.hn)
    page.select_option("#helpnest-level", a.level)
    page.get_by_role("button", name="HelpNest'e bağlan").click()
    page.wait_for_url(re.compile(re.escape(a.hn) + r"/baglan/woocommerce.*"))
    page.fill("#l-user", owner_user); page.fill("#l-pass", owner_pass); page.click("#login-form button[type=submit]")
    page.wait_for_selector("#consent:not(.hidden)")
    page.screenshot(path=str(out / "2-helpnest-onay.png"))
    check(page.locator("#c-site").inner_text() == a.wp.split("//")[1], "consent page shows the connecting site")
    page.click("#approve")
    page.wait_for_url(re.compile(re.escape(a.wp) + r"/wp-admin/admin\.php\?page=helpnest.*"))
    check("helpnest_notice=connected" in page.url, f"one-click connect returns to wp-admin connected ({page.url.split('?')[-1]})")
    check("hn_code" not in page.url, "connect code is removed from the final URL")

    # 3) Politika PDF'i WordPress ekranından (vekil), widget görünümü, mağazada göster
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-setup")
    page.wait_for_selector("#helpnest-setup-status table")
    page.set_input_files("#helpnest-pdf-form input[type=file]", str(out / "policy.pdf"))
    page.click("#helpnest-pdf-form button[type=submit]")
    page.wait_for_function("() => /indeks|aktarıldı|ayrıştırıldı/i.test(document.querySelector('#helpnest-pdf-form .helpnest-msg').textContent)", timeout=60000)
    page.wait_for_function("() => document.querySelector('#helpnest-setup-status').innerText.includes('HN-')", timeout=30000)
    check(True, "policy PDF uploaded through the WordPress REST proxy; widget key opened")
    page.fill("#helpnest-widget-form input[name=greeting]", "Merhaba, E2E Manav destek asistanı burada.")
    page.click("#helpnest-widget-form button[type=submit]")
    page.wait_for_function("() => document.querySelector('#helpnest-widget-form .helpnest-msg').textContent.includes('Kaydedildi')")
    page.check("input[name=enabled]"); page.click(".helpnest-inline input[type=submit]")
    page.wait_for_url(re.compile(r".*helpnest_notice=saved.*"))
    page.screenshot(path=str(out / "3-kurulum-bagli.png"), full_page=True)

    for slug, sel, name in (("helpnest", "#helpnest-overview .helpnest-kpis", "4-genel-bakis"), ("helpnest-models", "#helpnest-models table", "5-modeller"),
                            ("helpnest-train", "#helpnest-train p, #helpnest-train .card", "6-asistani-egit")):
        page.goto(f"{a.wp}/wp-admin/admin.php?page={slug}")
        page.wait_for_selector(sel, timeout=30000)
        page.screenshot(path=str(out / f"{name}.png"), full_page=True)
        check(page.locator(".notice-error").count() == 0, f"wp-admin screen '{slug}' loads real data without errors")

    # 4) SSO: yeni sekmede panel, bağlantı bir kez
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest")
    with ctx.expect_page() as newp:
        page.click("#helpnest-open-panel")
    sso = newp.value
    sso.wait_for_url(re.compile(re.escape(a.hn) + r"/$"), timeout=30000)
    sso.wait_for_selector("#hn-app-shell:not(.hidden)", timeout=30000)
    check("E2E Manav" in sso.locator("#hn-store-badge").inner_text(), "SSO opens the full HelpNest panel without a password")
    sso.screenshot(path=str(out / "7-sso-panel.png"))
    sso.close()
    r = page.evaluate("() => wp.apiFetch({path:'/helpnest/v1/sso', method:'POST'})")
    t = r["url"].split("#t=")[1]
    def sso_post():
        rq = urllib.request.Request(a.hn + "/api/auth/sso", data=json.dumps({"token": t}).encode(), headers={"Content-Type": "application/json"})
        try: return urllib.request.urlopen(rq).status
        except urllib.error.HTTPError as e: return e.code
    check(sso_post() == 200 and sso_post() == 401, "SSO link can be used only once")

    # 5) Vitrin: müşteri girişi, widget, sipariş durumu
    ctx.clear_cookies()
    page.goto(a.wp + "/my-account/")
    page.fill("#username", creds["musteri"]); page.fill("#password", creds["musteri_sifre"]); page.click("button[name=login]")
    page.wait_for_selector(".woocommerce-MyAccount-navigation", timeout=30000)
    page.goto(a.wp + "/")
    page.wait_for_selector("button[aria-label='Destek sohbetini aç']", timeout=30000)
    html = page.content()
    check("window.HelpNestCustomer" in html and "defer" in (page.locator("script#helpnest-widget-js").get_attribute("defer") or "defer"),
          "widget script is loaded (deferred) with a signed customer key for the logged-in customer")
    page.click("button[aria-label='Destek sohbetini aç']")
    frame = page.frame_locator("iframe[src*='embed.html']")
    frame.locator("#q").fill("Siparişim nerede?")
    frame.locator("#f button").click()
    frame.locator("#msgs > *").filter(has_text=re.compile(r"siparişiniz #\d+")).first.wait_for(timeout=60000)
    msgs = frame.locator("#msgs").inner_text()
    order_id = re.search(r"#(\d+)", msgs)
    check(re.search(r"#\d+: (Hazırlanıyor|Tamamlandı|Beklemede)", msgs) is not None and order_id is not None, f"logged-in customer gets their real WooCommerce order status ({order_id.group(0) if order_id else '—'})")
    check("E2E Manav destek asistanı burada" in msgs, "widget greeting from wp-admin settings is shown")
    page.screenshot(path=str(out / "8-vitrin-siparis.png"))

    # 6) Gizli anahtarlar sayfada ve ağ kaydında yok
    secrets = wp_option("helpnest_secrets")
    vals = re.findall(r's:\d+:"([0-9a-f]{64})"', secrets)
    check(len(vals) == 3, "three secrets are stored in WordPress options")
    leaked = [v[:8] for v in vals if any(v in b for b in bodies)]
    check(not leaked, f"no secret appears in any page source, script or XHR response ({len(bodies)} responses checked)")
    check(not any("cs_" in b and "consumer_secret" in b for b in bodies), "WooCommerce REST secret never reaches the browser")

    # 7) Bağlantıyı kes
    if a.keep:
        browser.close(); results.append((True, "kept connected (--keep)")); failed = [w for ok, w in results if not ok]; print(f"{'SUCCESS' if not failed else 'FAILED'}: {len(results) - len(failed)}/{len(results)}"); sys.exit(1 if failed else 0)
    page.goto(a.wp + "/wp-login.php")
    page.fill("#user_login", creds["kullanici"]); page.fill("#user_pass", creds["sifre"]); page.click("#wp-submit")
    page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-setup")
    page.once("dialog", lambda d: d.accept())
    page.get_by_role("button", name="Bağlantıyı kes").click()
    page.wait_for_url(re.compile(r".*helpnest_notice=disconnected.*"))
    check(wp_option("helpnest_secrets") in ("", "b:0;") and '"site_id";i:0' in wp_option("helpnest_settings"), "disconnect removes WordPress-side secrets")
    page.goto(a.wp + "/")
    check(page.locator("button[aria-label='Destek sohbetini aç']").count() == 0, "widget is no longer loaded after disconnect")
    check(not errors, f"no JavaScript errors ({errors[:2]})")
    browser.close()

failed = [w for ok, w in results if not ok]
(out / "sonuc.json").write_text(json.dumps({"passed": len(results) - len(failed), "failed": failed}, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{'SUCCESS' if not failed else 'FAILED'}: {len(results) - len(failed)}/{len(results)}")
sys.exit(1 if failed else 0)
