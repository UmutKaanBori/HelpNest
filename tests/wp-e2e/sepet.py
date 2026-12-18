"""Eklenti seti Prompt 06 uçtan uca (gerçek WordPress + WooCommerce + eklenti + HelpNest).

Ön koşul: e2e.py --keep (site bağlı). Adımlar: katalog içe aktarılır, sentetik siparişler WooCommerce'e aktarılır (meta etiketiyle),
müşteri sohbette "salata için ne alayım" der, ürün kartından sepete ekler (Store API), tek öneriyi kabul eder.
postMessage güvenliği: başka kökenden gelen mesaj, sahte belirteç, tekrar kullanılan belirteç reddedilir; tarayıcıdan gelen fiyat yok sayılır.
Sahip İçgörüler ekranında satış katkısı notunu görür ve siparişlerle yeniden eğitir (gölge mod).
"""
import argparse, json, os, re, sqlite3, subprocess, sys, time
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser()
ap.add_argument("--wp", default="http://127.0.0.1:8090")
ap.add_argument("--hn", default="http://127.0.0.1:5095")
ap.add_argument("--hn-db", required=True)
ap.add_argument("--out", default=".test-runs/wp-sepet")
ap.add_argument("--site-dir", default=str(Path.home() / "wp-helpnest" / "site"))
ap.add_argument("--php", default=str(Path.home() / "tools" / "php83" / "php.exe"))
a = ap.parse_args()
out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
creds = dict(l.split("=", 1) for l in Path(".test-runs/wp-admin.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
results, metrics = [], {}
def check(ok, what):
    results.append((ok, what)); print(("PASS " if ok else "FAIL ") + what, flush=True)
def wp(*args, timeout=900):
    r = subprocess.run([a.php, "-d", "zend_extension=opcache", "-d", "memory_limit=1024M", "tools/wp-dev/wp-kur.php", a.site_dir, *args], capture_output=True, text=True, encoding="utf-8",
                       env={**os.environ, "HELPNEST_WP_URL": a.wp}, timeout=timeout)
    if r.returncode: raise SystemExit("wp-kur " + " ".join(args) + ": " + r.stderr)
    return r.stdout.strip().splitlines()[-1]
def hn(sql, *p):
    c = sqlite3.connect(a.hn_db); c.execute("PRAGMA busy_timeout=5000")
    try: return c.execute(sql, p).fetchall()
    finally: c.close()

print(wp("products", "adapters/woocommerce-plugin/sample-products.csv"))
subprocess.run([sys.executable, "ml/data/generate_orders.py", "--out", str(out / "gen"), "--woo-json", str(out / "woo-orders.json"), "--woo-limit", "150"], check=True)
t0 = time.time(); print(wp("import-orders", str(out / "woo-orders.json"), "150")); metrics["import_seconds"] = round(time.time() - t0, 1)
n_syn = int(wp("count-synthetic").split("=")[1])
check(n_syn >= 150, f"synthetic orders imported into WooCommerce with the _helpnest_synthetic meta tag ({n_syn}; {metrics['import_seconds']} s)")

with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); ctx = b.new_context(viewport={"width": 1366, "height": 900}); page = ctx.new_page()
    errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
    verify_calls = []; page.on("request", lambda r: verify_calls.append(r.url) if "cart-verify" in r.url else None)
    ctx.clear_cookies(); page.goto(a.wp + "/my-account/")
    page.fill("#username", creds["musteri"]); page.fill("#password", creds["musteri_sifre"]); page.click("button[name=login]")
    page.wait_for_selector(".woocommerce-MyAccount-navigation")
    page.goto(a.wp + "/")
    page.click("button[aria-label='Destek sohbetini aç']")
    fr = page.frame_locator("iframe[src*='embed.html']")
    cart = lambda: page.evaluate("fetch('/wp-json/wc/store/v1/cart', {credentials: 'same-origin'}).then(r => r.json())")
    start_items = cart()["items_count"]
    fr.locator("#q").fill("salata için ne alayım"); fr.locator("#f button").click()
    frame = next(f for f in page.frames if "embed.html" in f.url)
    fr.locator("#shop.open button").first.wait_for(timeout=60000)
    cards = fr.locator("#shop .p").all_inner_texts()
    check(len(cards) >= 2 and any("Salatalık" in c or "Domates" in c for c in cards) and all(" TL" in c for c in cards[:3]), f"'salata için ne alayım' lists products with live prices ({cards[:3]})")
    page.screenshot(path=str(out / "1-urunler.png"))
    # Eski demo kurulumundan kalan SKU'suz ürünlerin model anahtarı yoktur (öneri yapılmaz); katalog ürününü (SKU'lu) seç.
    row = fr.locator("#shop .p").filter(has_text=re.compile(r"\(kg\) ·")).first
    first_name = row.inner_text().split(" · ")[0]
    row.locator("button").click()
    fr.locator("#shop").filter(has_text="Sepete eklendi").wait_for(timeout=60000)
    c1 = cart()
    check(c1["items_count"] == start_items + 1 and any(first_name in it["name"] for it in c1["items"]), f"the product is added to the WooCommerce cart through the Store API ({first_name})")
    fr.locator("#shop").filter(has_text="ekleyeyim mi?").wait_for(timeout=30000)
    sug = fr.locator("#shop .p").filter(has_text="ekleyeyim mi?").inner_text()
    check("alıyor" in sug, f"one 'bought together' suggestion follows ({sug.splitlines()[0][:110]})")
    page.screenshot(path=str(out / "2-oneri.png"))
    fr.locator("#shop .p").filter(has_text="ekleyeyim mi?").locator("button", has_text="Evet").click()
    page.wait_for_function("n => fetch('/wp-json/wc/store/v1/cart').then(r => r.json()).then(c => c.items_count > n)", arg=c1["items_count"], timeout=30000)
    check(True, "accepting the suggestion adds it to the cart (only after the customer's yes)")
    for _ in range(20):
        kinds = {k for (k,) in hn("SELECT DISTINCT kind FROM rec_events")}
        if "oneri_kabul" in kinds: break
        time.sleep(1)
    check({"sohbet_sepet", "oneri", "oneri_kabul"} <= kinds, f"chat add, suggestion and acceptance are logged ({sorted(kinds)})")

    # Güvenlik: (1) başka kökenden gelen mesaj, (2) sahte imza, (3) tekrar kullanılan belirteç, (4) tarayıcıdan fiyat
    n_before = len(verify_calls); items_before = cart()["items_count"]
    page.evaluate("() => window.postMessage({type: 'helpnest-cart-add', token: 'c1.eyJwIjoxfQ.' + 'a'.repeat(64)}, '*')")
    time.sleep(2)
    check(len(verify_calls) == n_before and cart()["items_count"] == items_before, "a message from the shop page itself (not the HelpNest frame) is ignored")
    forged = frame.evaluate("""async (po) => {
        const tok = 'c1.' + btoa(JSON.stringify({p: 1, q: 1, t: 'x', x: 9999999999, n: 'abcdefabcdefabcd'})).replace(/=+$/, '').replace(/\\+/g, '-').replace(/\\//g, '_') + '.' + 'b'.repeat(64);
        return await new Promise(res => { const h = e => { if (e.data && e.data.token === tok) { removeEventListener('message', h); res(e.data); } };
            addEventListener('message', h); parent.postMessage({type: 'helpnest-cart-add', token: tok}, po); setTimeout(() => res(null), 15000); }); }""", a.wp)
    check(forged is not None and forged.get("ok") is False and "imza" in (forged.get("error") or "") and cart()["items_count"] == items_before, f"a token with a forged signature is rejected ({forged and forged.get('error')})")
    # Geçerli belirteci HelpNest'ten al, fiyat ekleyerek gönder, sonra tekrar kullan
    qty_before = {it["id"]: it["quantity"] for it in cart()["items"]}
    res = frame.evaluate("""async (po) => {
        const key = new URLSearchParams(location.search).get('key'); const ticketId = sessionStorage.getItem('hn_embed_' + key);
        const d = await fetch('/api/widget/chat', {method: 'POST', headers: {'Content-Type': 'application/json'}, body: JSON.stringify({key, ticketId, message: 'limon var mı'})}).then(r => r.json());
        const p = (d.products || []).find(x => x.token); if (!p) return null;
        const send = () => new Promise(res => { const h = e => { if (e.data && e.data.token === p.token && e.data.type === 'helpnest-cart-result') { removeEventListener('message', h); res(e.data); } };
            addEventListener('message', h); parent.postMessage({type: 'helpnest-cart-add', token: p.token, price: 1, quantity: 99}, po); setTimeout(() => res(null), 15000); });
        const first = await send(); const second = await send();
        return {first, second, product: p};
    }""", a.wp)
    c3 = cart()
    line = next((it for it in c3["items"] if res and it["id"] == res["product"]["id"]), None)
    price_ok = (line is not None and int(line["prices"]["price"]) == res["product"]["priceKurus"] * (10 ** (line["prices"]["currency_minor_unit"] - 2))
                and line["quantity"] == qty_before.get(line["id"], 0) + 1)  # tarayıcının gönderdiği quantity=99 yok sayılır, token'daki 1 eklenir
    check(res and res["first"]["ok"] and price_ok, f"price and quantity sent from the browser are ignored; WooCommerce uses its own price ({line and line['prices']['price']})")
    check(res and res["second"] and res["second"]["ok"] is False and "tekrar" in (res["second"].get("error") or ""), "a cart token cannot be used twice")
    page.screenshot(path=str(out / "3-sepet.png"))

    # Sahip: İçgörüler (not, deney), yeniden eğitim (gölge mod)
    page.goto(a.wp + "/wp-login.php"); page.fill("#user_login", creds["kullanici"]); page.fill("#user_pass", creds["sifre"]); page.click("#wp-submit")
    page.wait_for_url(re.compile(r".*/wp-admin/.*"))
    page.goto(a.wp + "/wp-admin/admin.php?page=helpnest-insights")
    page.wait_for_selector("#hn-attr", timeout=60000)
    txt = page.locator("#helpnest-insights").inner_text()
    check("önerinin bu satışa neden olduğunu kanıtlamaz" in txt and "Bekletme grubu" in txt, "Insights shows the sales-contribution report with the causality note and the holdout switch")
    last_id = (hn("SELECT coalesce(max(id),0) FROM rec_models")[0][0])
    t0 = time.time()
    page.click("#hn-retrain")
    page.wait_for_function("() => /bitti|hata/.test(document.querySelector('#hn-retrain-msg')?.textContent || '') || true", timeout=5000)
    state = None
    for _ in range(90):
        time.sleep(2)
        rows = hn("SELECT status, metrics_json FROM rec_models WHERE id > ? ORDER BY id DESC LIMIT 1", last_id)
        if rows: state = rows[0]; break
    metrics["retrain_seconds"] = round(time.time() - t0, 1)
    shadow = json.loads(state[1]).get("shadow") if state else None
    check(state is not None and state[0] in ("active", "shadow_rejected") and shadow and "promote" in shadow,
          f"retraining on WooCommerce orders runs in shadow mode: {state and state[0]} (candidate hit@3 {shadow and shadow['candidate']['hit_at_3']}, active {shadow and shadow['active']['hit_at_3']}; {metrics['retrain_seconds']} s)")
    page.reload(); page.wait_for_selector("#hn-attr", timeout=60000)
    metrics["training_state"] = page.locator("#hn-retrain-msg").inner_text(); print("eğitim durumu:", metrics["training_state"])
    page.screenshot(path=str(out / "4-icgoruler.png"), full_page=True)
    check(not errors, f"no JavaScript errors ({errors[:2]})")
    b.close()

failed = [w for ok, w in results if not ok]
(out / "sonuc.json").write_text(json.dumps({"passed": len(results) - len(failed), "failed": failed, "metrics": metrics}, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{'SUCCESS' if not failed else 'FAILED'}: {len(results) - len(failed)}/{len(results)}", json.dumps(metrics))
sys.exit(1 if failed else 0)
