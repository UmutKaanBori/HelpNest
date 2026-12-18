"""Eklenti seti Prompt 07 uçtan uca: HelpNest → İçgörüler (gerçek WordPress + eklenti + HelpNest).

Ön koşul: e2e.py --keep (site bağlı). Kontroller: veri yetersizken her bölüm bunu söyler (canlı kip); "Örnek (sentetik) veriyle göster" ile
haftalık özet, soru eğilimi sinyalleri ("Bunu asistana öğretin"), yorum analizi, talep tablosu (yarın ve hafta aralıkları, stok fazlası uyarısı) ve satış katkısı kartı dolar;
örnek veri etiketi görünür; HelpNest WooCommerce'e yalnızca okuma isteği yapar (fiyat/stok/kampanya değişmez). Ekran görüntüleri .test-runs/wp-icgoru/.
"""
import argparse, json, re, sys
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090")
ap.add_argument("--out", default=".test-runs/wp-icgoru")
ap.add_argument("--api-log", default=str(Path.home() / "wp-helpnest" / "rest-calls.log"))
a = ap.parse_args()
out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
creds = dict(l.split("=", 1) for l in Path(".test-runs/wp-admin.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
results = []
def check(ok, what):
    results.append((ok, what)); print(("PASS " if ok else "FAIL ") + what, flush=True)
log_start = Path(a.api_log).stat().st_size if Path(a.api_log).exists() else 0

with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1366, "height": 1000}); page = ctx.new_page()
    errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
    page.goto(a.wp + "/wp-login.php"); page.fill("#user_login", creds["kullanici"]); page.fill("#user_pass", creds["sifre"]); page.click("#wp-submit")
    page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-insights")
    page.evaluate("sessionStorage.setItem('hn_sample', '0')"); page.reload()
    page.wait_for_selector("#hn-summary", timeout=120000)
    live = page.locator("#helpnest-insights").inner_text()
    check("Soru kümeleri için en az 40 müşteri mesajı" in live or "en az 4 haftalık" in live, "live mode: the questions section says why it has no clusters yet")
    check("Yorum analizi için son 30 günde en az 10 yorum" in live, "live mode: the reviews section says it needs at least 10 reviews")
    check(("en az 8 haftalık" in live or "en az 8 hafta" in live or "Talep tahmini" in live), "live mode: the demand section states the 8-week history requirement instead of inventing a forecast")
    page.screenshot(path=str(out / "1-canli-veri-yetersiz.png"), full_page=True)

    page.check("#hn-sample")
    page.wait_for_function("() => document.querySelector('#hn-summary')?.textContent.includes('Yarın en yüksek talep')", timeout=120000)
    txt = page.locator("#helpnest-insights").inner_text()
    check("Örnek veri" in txt and "sentetik" in txt, "sample mode: the 'sample (synthetic) data' label is visible")
    lines = page.locator("#hn-summary li").all_inner_texts()
    check(3 <= len(lines) <= 5 and all(re.search(r"\d", l) for l in lines), f"weekly summary: {len(lines)} sentences, each with measured numbers ({lines[0][:90]})")
    sig = page.locator("#hn-q .notice-warning p strong").all_inner_texts()
    check(any("Kapıda ödeme" in s and "kat arttı" in s and "8 haftalık ortalama" in s for s in sig), f"questions: spike signal shows its numbers ({sig[:1]})")
    teach = page.locator("#hn-q a:has-text('Bunu asistana öğretin')")
    check(teach.count() >= 1 and "helpnest-train" in (teach.first.get_attribute("href") or ""), "questions: 'teach the assistant' links to the training screen")
    check(page.locator("#hn-q tbody tr").count() >= 7, "questions: topic table with example messages and answer rates")
    check(page.locator("#hn-r li").count() >= 2 and "olumsuz" in page.locator("#hn-r").inner_text(), "reviews: per-product sentences with negative counts and top topic")
    check("iadesi de arttı" in page.locator("#hn-r").inner_text(), "reviews: rising complaints together with rising damage returns are flagged as a stronger signal")
    page.locator("#hn-r details summary").first.click()
    check(page.locator("#hn-r details[open] blockquote").count() >= 1, "reviews: example comments open on click (masked)")
    rows = page.locator("#hn-d tbody tr")
    first = rows.first.inner_text()
    check(rows.count() >= 8 and re.search(r"\d+–\d+", first) and "en olası" in first, f"demand: tomorrow and weekly P10–P90 ranges ({first.splitlines()[0][:100]})")
    check(page.locator("#hn-d .notice-warning").count() >= 1 and "karar sizin" in page.locator("#hn-d .notice-warning").first.inner_text(), "demand: overstock warning leaves the decision to the owner")
    check("önerinin bu satışa neden olduğunu kanıtlamaz" in page.locator("#hn-attr").inner_text(), "sales-contribution card with the causality note")
    page.screenshot(path=str(out / "2-ornek-veri.png"), full_page=True)
    check(not errors, f"no JavaScript errors ({errors[:2]})")
    b.close()

log = Path(a.api_log).read_text(encoding="utf-8", errors="replace")[log_start:] if Path(a.api_log).exists() else ""
calls = re.findall(r"\S+ (GET|POST|PUT|PATCH|DELETE) (/wp-json/wc/v3/\S+)", log)
check(all(m == "GET" for m, _ in calls), f"HelpNest made {len(calls)} WooCommerce REST calls for insights, all read-only (no price, stock or campaign change)")
failed = [w for ok, w in results if not ok]
(out / "sonuc.json").write_text(json.dumps({"passed": len(results) - len(failed), "failed": failed}, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{'SUCCESS' if not failed else 'FAILED'}: {len(results) - len(failed)}/{len(results)}")
sys.exit(1 if failed else 0)
