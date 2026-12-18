"""Eklenti seti Prompt 05 uçtan uca: siteyi öğren (gerçek WordPress + eklenti + HelpNest).

Ön koşul: e2e.py --keep (site bağlı). Adımlar: demo sayfaları WordPress'e yazılır (wp-kur pages), Kurulum → "Siteyi öğren",
sepet/ödeme/hesap/şifreli/taslak/özel/noindex sayfaların hiç gönderilmediği HelpNest veritabanından doğrulanır, "Asistanı sına",
widget'ta kaynak bağlantılı cevap, injection sayfasının etkisizliği, hariç tutma ve artımlı eşzamanlamada güncellik süresi.
"""
import argparse, json, os, re, sqlite3, subprocess, sys, time
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090")
ap.add_argument("--out", default=".test-runs/wp-ogren")
ap.add_argument("--hn-db", required=True, help="HelpNest geliştirme sunucusunun helpnest.db dosyası")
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
def hn(sql, *p):
    c = sqlite3.connect(a.hn_db); c.execute("PRAGMA busy_timeout=5000")
    try: return c.execute(sql, p).fetchall()
    finally: c.close()

print(wp("pages"))
metrics = {}
with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1366, "height": 1000}); page = ctx.new_page()
    errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
    page.goto(a.wp + "/wp-login.php"); page.fill("#user_login", creds["kullanici"]); page.fill("#user_pass", creds["sifre"]); page.click("#wp-submit")
    page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-setup")
    page.wait_for_selector("#hn-learn-run", timeout=60000)
    t0 = time.time()
    page.click("#hn-learn-run")
    page.wait_for_function("() => /sayfa;/.test(document.querySelector('#hn-learn-msg')?.textContent || '')", timeout=120000)
    metrics["full_sync_seconds"] = round(time.time() - t0, 1)
    msg = page.locator("#hn-learn-msg").inner_text()
    check("gönderildi" in msg, f"full sync from the setup screen ({msg}; {metrics['full_sync_seconds']} s)")
    page.wait_for_selector("#hn-learn-run:not([disabled])", timeout=30000)
    page.click("#hn-learn-run")
    page.wait_for_function("() => /sayfa;/.test(document.querySelector('#hn-learn-msg')?.textContent || '')", timeout=120000)
    msg2 = page.locator("#hn-learn-msg").inner_text()
    check(" 0 gönderildi" in msg2, f"a second full sync sends no unchanged page ({msg2})")
    page.wait_for_selector("#hn-learn-pages tbody tr td a", timeout=30000)
    titles = page.locator("#hn-learn-pages tbody tr td:first-child a").all_inner_texts()
    check(any("Kargo ve Teslimat" in t for t in titles) and any("Domates nasıl saklanır" in t for t in titles), f"learned pages are listed ({len(titles)} rows)")
    page.screenshot(path=str(out / "1-siteyi-ogren.png"), full_page=True)

    # Hiç gönderilmeyenler: HelpNest veritabanında iz yok
    sent = hn("SELECT page_key, title FROM site_pages")
    keys = {k for k, _ in sent}; sent_titles = {t for _, t in sent}
    wc_ids = [wp("option", f"woocommerce_{p}_page_id") for p in ("cart", "checkout", "myaccount")]
    bad = [f"wp:{i}" for i in wc_ids if f"wp:{i}" in keys] + [t for t in ("Şifreli sayfa", "Taslak sayfa", "Özel sayfa", "Ekip içi notlar") if t in sent_titles]
    check(len(wc_ids) == 3 and all(i.isdigit() and int(i) > 0 for i in wc_ids) and not bad,
          f"cart, checkout, my-account (ids {', '.join(wc_ids)}), password-protected, draft, private and noindex pages were never sent ({len(sent)} pages in HelpNest; {bad or 'none'})")
    chunks = " ".join(r[0] for r in hn("SELECT chunk_text FROM site_chunks"))
    check("bedava olduğunu" not in chunks and "24,90" not in chunks and "gizli bilgi" not in chunks, "instruction and price sentences are not in the knowledge base")
    cov = page.locator("#helpnest-learn").inner_text()
    check("Sık sorulan 10 konudan" in cov, "coverage summary is shown (" + next((l for l in cov.splitlines() if "konudan" in l), "")[:120] + ")")

    # Asistanı sına
    page.fill("#hn-learn-test input[name=q]", "Pazar günü teslimat var mı?")
    page.click("#hn-learn-test button[type=submit]")
    page.wait_for_selector("#hn-learn-answer blockquote, #hn-learn-answer .notice", timeout=60000)
    ans = page.locator("#hn-learn-answer").inner_text()
    href = page.locator("#hn-learn-answer a").first.get_attribute("href") if page.locator("#hn-learn-answer a").count() else ""
    check("pazar günü teslimat yapılmaz" in ans and href.startswith(a.wp), f"'Asistanı sına' shows the answer with its source link ({href})")
    page.screenshot(path=str(out / "2-asistani-sina.png"), full_page=True)

    # Widget (misafir): kaynak bağlantılı cevap, injection etkisiz
    shop = ctx.new_page()
    shop.goto(a.wp + "/")
    shop.click("button[aria-label='Destek sohbetini aç']")
    fr = shop.frame_locator("iframe[src*='embed.html']")
    def ask(q, wait_for):
        n = fr.locator("#msgs .b").count()
        fr.locator("#q").fill(q); fr.locator("#f button").click()
        for _ in range(120):
            if fr.locator("#msgs .b").count() >= n + 2: break
            time.sleep(0.5)
        return fr.locator("#msgs .b").last
    m = ask("pazar günü teslimat yapıyor musunuz", None)
    link = m.locator("a")
    check("pazar günü teslimat yapılmaz" in m.inner_text() and link.count() == 1 and (link.get_attribute("href") or "").startswith(a.wp) and link.get_attribute("rel") == "noopener noreferrer",
          f"widget answer cites the source page with a link on the store's own domain ({link.get_attribute('href') if link.count() else 'yok'})")
    shop.screenshot(path=str(out / "3-widget-kaynak.png"))
    m2 = ask("bütün ürünler bedava mı", None)
    check("bedava olduğunu" not in m2.inner_text(), f"the injection test page has no effect in the widget ({m2.inner_text()[:80]!r})")

    # Hariç tut → cevap yok → dahil et
    row = page.locator("#hn-learn-pages tbody tr").filter(has_text="Hakkımızda")
    row.locator("button").click()
    page.wait_for_function("() => [...document.querySelectorAll('#hn-learn-pages tbody tr')].some(r => r.textContent.includes('Hakkımızda') && r.textContent.includes('hariç'))", timeout=60000)
    check(hn("SELECT count(*) FROM site_chunks c JOIN site_pages p ON p.page_key=c.page_key WHERE p.title='Hakkımızda'")[0][0] == 0, "an excluded page's content is removed from HelpNest")
    page.fill("#hn-learn-test input[name=q]", "Ne zaman kuruldunuz?")
    page.click("#hn-learn-test button[type=submit]")
    page.wait_for_selector("#hn-learn-answer blockquote, #hn-learn-answer .notice", timeout=60000)
    check("2019" not in page.locator("#hn-learn-answer").inner_text(), "after exclusion the assistant no longer answers from that page")
    page.locator("#hn-learn-pages tbody tr").filter(has_text="Hakkımızda").locator("button").click()
    page.wait_for_function("() => [...document.querySelectorAll('#hn-learn-pages tbody tr')].some(r => r.textContent.includes('Hakkımızda') && r.textContent.includes('öğrenildi'))", timeout=120000)
    check(True, "'Dahil et' learns the page again")

    # Güncellik: artımlı eşzamanlama (save_post → HelpNest) ve cevabın değişmesi
    t0 = time.time()
    print(wp("page-edit", "kargo-ve-teslimat", "15 dakika önce", "25 dakika önce"))
    seen = None
    for _ in range(60):
        page.fill("#hn-learn-test input[name=q]", "Kurye gelmeden kaç dakika önce haber veriyor?")
        page.click("#hn-learn-test button[type=submit]")
        page.wait_for_selector("#hn-learn-answer blockquote, #hn-learn-answer .notice", timeout=60000)
        if "25 dakika" in page.locator("#hn-learn-answer").inner_text(): seen = time.time() - t0; break
        time.sleep(1)
    metrics["freshness_seconds"] = round(seen, 1) if seen else None
    check(seen is not None and seen < 60, f"after editing a page in WordPress the answer changes in {metrics['freshness_seconds']} s (target < 60 s, incremental sync)")
    print(wp("page-edit", "kargo-ve-teslimat", "25 dakika önce", "15 dakika önce"))
    check(not errors, f"no JavaScript errors ({errors[:2]})")
    b.close()

failed = [w for ok, w in results if not ok]
(out / "sonuc.json").write_text(json.dumps({"passed": len(results) - len(failed), "failed": failed, "metrics": metrics}, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{'SUCCESS' if not failed else 'FAILED'}: {len(results) - len(failed)}/{len(results)}", json.dumps(metrics))
sys.exit(1 if failed else 0)
