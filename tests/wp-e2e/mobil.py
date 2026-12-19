"""Sohbet penceresi 360 px genişlikte: pencere ekrana sığıyor mu, içerik yatay taşıyor mu, misafire verilen giriş bağlantısı tıklanıyor mu.
Ayrıca giriş yapmış müşteri "Yeni" görüşmede müşteri olarak kalıyor mu. Ekran görüntüleri .test-runs/mobil/."""
import re, sys, json
from pathlib import Path
from playwright.sync_api import sync_playwright
WP = "http://127.0.0.1:8090"; out = Path(".test-runs/mobil"); out.mkdir(parents=True, exist_ok=True)
acc = dict(l.split("=", 1) for l in Path(".test-runs/wp-demo-hesaplar.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
email = acc["musteri2"].split(" ")[0]; pw = re.search(r"sifre=(\S+)", acc["musteri2"]).group(1)
res = []
def check(ok, what): res.append(ok); print(("PASS " if ok else "FAIL ") + what, flush=True)
with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge")
    ctx = b.new_context(viewport={"width": 360, "height": 740}, is_mobile=True, has_touch=True); page = ctx.new_page()
    page.goto(WP + "/"); page.click("button[aria-label='Destek sohbetini aç']")
    fr = page.frame_locator("iframe[src*='embed.html']"); fr.locator("#q").wait_for(timeout=30000)
    box = page.locator("iframe[src*='embed.html']").bounding_box()
    check(box["x"] >= 0 and box["width"] >= 330 and box["x"] + box["width"] <= 360 and box["y"] >= 0 and box["y"] + box["height"] <= 740, f"chat window fits a 360×740 screen ({box})")
    n = fr.locator("#msgs > *").count(); fr.locator("#q").fill("siparişim nerede"); fr.locator("#f button").click(); fr.locator("#msgs > *").nth(n + 1).wait_for(timeout=60000)
    frame = next(f for f in page.frames if "embed.html" in f.url)
    over = frame.evaluate("() => ({sw: document.documentElement.scrollWidth, cw: document.documentElement.clientWidth})")
    check(over["sw"] <= over["cw"] + 1, f"no horizontal overflow inside the chat ({over})")
    link = fr.locator("#msgs a[href$='/my-account/']").last
    check(link.count() == 1 and link.get_attribute("target") == "_top", "the login address in the guest answer is a clickable link that opens in the shop window")
    page.screenshot(path=str(out / "360-misafir.png"))
    link.click(); page.wait_for_url(re.compile(r".*/my-account/.*"), timeout=30000)
    check("/my-account/" in page.url, f"clicking it opens the shop's login page ({page.url})")
    # Giriş → sipariş → Yeni → yine müşteri
    page.fill("#username", email); page.fill("#password", pw); page.click("button[name=login]"); page.wait_for_selector(".woocommerce-MyAccount-navigation")
    page.goto(WP + "/"); page.click("button[aria-label='Destek sohbetini aç']"); fr = page.frame_locator("iframe[src*='embed.html']"); fr.locator("#q").wait_for(timeout=30000)
    def ask(t):
        n = fr.locator("#msgs > *").count(); fr.locator("#q").fill(t); fr.locator("#f button").click(); fr.locator("#msgs > *").nth(n + 1).wait_for(timeout=60000); page.wait_for_timeout(600)
        return fr.locator("#msgs").inner_text()
    a1 = ask("siparişim nerede")
    fr.locator("#new-btn").click(); page.wait_for_timeout(2500)
    a2 = ask("siparişim nerede")
    check("Son siparişiniz" in a1 and "Son siparişiniz" in a2.split("siparişim nerede")[-1] and "giriş yapın" not in a2.split("siparişim nerede")[-1], "after 'Yeni' the logged-in customer is still recognised (no login request)")
    page.screenshot(path=str(out / "360-musteri-yeni.png"))
    b.close()
print(("SUCCESS" if all(res) else "FAILED") + f": {sum(res)}/{len(res)}")
sys.exit(0 if all(res) else 1)
