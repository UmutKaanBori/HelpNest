"""Eklenti seti Prompt 04 uçtan uca: aynı fotoğrafın başka siparişte tekrar kullanılması → sahibe "Dikkat" kutusu.

Ön koşul: e2e.py --keep (site bağlı) ve iade.py (sipariş #16 için foto1.jpg ile talep açıldı) çalıştırılmış olmalı.
Müşteri yeni bir siparişte aynı fotoğrafı yükler. Beklenen: talep normal açılır (durum İnceleniyor), müşteri uyarı görmez,
sahip ayrıntıda iki fotoğrafı yan yana ve gerekçeyi görür, "yerindeydi" geri bildirimi kaydedilir. Fotoğraflar SENTETİK.
"""
import argparse, json, os, re, subprocess, sys
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090")
ap.add_argument("--out", default=".test-runs/wp-uyari")
ap.add_argument("--photos", default=".test-runs/wp-iade")
ap.add_argument("--site-dir", default=str(Path.home() / "wp-helpnest" / "site"))
ap.add_argument("--php", default=str(Path.home() / "tools" / "php83" / "php.exe"))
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

photo = Path(a.photos) / "foto1.jpg"
if not photo.exists(): raise SystemExit("önce iade.py çalıştırın (foto1.jpg yok)")
# Aynı fotoğrafın küçültülmüş ve yeniden sıkıştırılmış hali (SHA-256 eşleşmez, algısal özet eşleşir). Kırpma pHash'in zayıf noktası (ml/fraud/RAPOR.md).
from PIL import Image
im = Image.open(photo); w, h = im.size
im.resize((w * 3 // 4, h * 3 // 4)).save(out / "tekrar.jpg", quality=60)
order = wp("new-order").split("=")[1]
print("yeni sipariş", order)

with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1366, "height": 900}); page = ctx.new_page()
    errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
    # 1) Müşteri yeni siparişte aynı fotoğrafla talep açar
    ctx.clear_cookies(); page.goto(a.wp + "/my-account/")
    page.fill("#username", creds["musteri"]); page.fill("#password", creds["musteri_sifre"]); page.click("button[name=login]")
    page.wait_for_selector(".woocommerce-MyAccount-navigation")
    page.click(".woocommerce-MyAccount-navigation a:has-text('İade taleplerim')")
    page.wait_for_selector("form.helpnest-return-form")
    opts = page.locator("#hn-line option").all_inner_texts()
    idx = next((i for i, o in enumerate(opts) if "#" + order in o), None)
    check(idx is not None, f"the new order #{order} is offered in the return form")
    page.select_option("#hn-line", index=idx or 0)
    page.select_option("#hn-reason", "curuk")
    page.fill("#hn-desc", "Yine çürük geldi.")
    page.set_input_files("#hn-photos", [str(out / "tekrar.jpg")])
    page.click("form.helpnest-return-form button[type=submit]")
    page.wait_for_selector(".woocommerce-message, .woocommerce-error, .wc-block-components-notice-banner", timeout=60000)
    note = page.locator(".woocommerce-message, .woocommerce-error, .wc-block-components-notice-banner").first.inner_text()
    body = page.locator("body").inner_text()
    check("alındı" in note, f"the return is accepted normally ({note.strip()[:60]})")
    check(not any(w in body for w in ("Dikkat", "benziyor", "incelemenizi", "İncelemenizi")), "the customer sees no alert or label")
    page.screenshot(path=str(out / "1-musteri.png"), full_page=True)

    # 2) Sahip: listede etiket, ayrıntıda Dikkat kutusu ve yan yana fotoğraflar
    page.goto(a.wp + "/wp-login.php"); page.fill("#user_login", creds["kullanici"]); page.fill("#user_pass", creds["sifre"]); page.click("#wp-submit")
    page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-returns")
    page.wait_for_selector("#helpnest-returns [data-r]", timeout=60000)
    row = page.locator("#helpnest-returns tbody tr").filter(has_text="#" + order).first
    check("İncelemenizi öneririz" in row.inner_text() and "İnceleniyor" in row.inner_text(), "owner list shows 'İncelemenizi öneririz' and the status stays 'İnceleniyor'")
    row.locator("[data-r]").click()
    page.wait_for_selector("#hn-alerts", timeout=30000)
    box = page.locator("#hn-alerts").inner_text()
    earlier = re.search(r"tarihli #(\d+) siparişinin", box)
    check(earlier is not None and earlier.group(1) != order and "benzerlik %" in box, f"the alert names the earlier return's order and the similarity ({box.splitlines()[1][:100] if len(box.splitlines()) > 1 else box[:100]})")
    page.wait_for_function("() => { const i = [...document.querySelectorAll('#hn-alerts img')]; return i.length === 2 && i.every(x => x.complete && x.naturalWidth > 0); }", timeout=30000)
    check(True, "both photos are shown side by side through the WordPress proxy")
    check(page.locator("#hn-decide [data-a=approve]").count() == 1, "the decision buttons are unchanged (the owner decides)")
    page.screenshot(path=str(out / "2-dikkat.png"), full_page=True)
    page.click("#hn-alerts [data-fb='1']")
    page.wait_for_selector("#hn-alerts :text('Geri bildiriminiz: yerindeydi')", timeout=30000)
    check(True, "'Bu uyarı yerindeydi' is recorded and shown")
    page.reload(); page.wait_for_selector("#hn-alerts", timeout=30000)
    check("yerindeydi" in page.locator("#hn-alerts").inner_text(), "feedback persists after reload")
    page.screenshot(path=str(out / "3-geri-bildirim.png"), full_page=True)
    check(not errors, f"no JavaScript errors ({errors[:2]})")
    b.close()

failed = [w for ok, w in results if not ok]
(out / "sonuc.json").write_text(json.dumps({"passed": len(results) - len(failed), "failed": failed}, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{'SUCCESS' if not failed else 'FAILED'}: {len(results) - len(failed)}/{len(results)}")
sys.exit(1 if failed else 0)
