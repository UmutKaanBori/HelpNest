"""Oturum testi: mağazada yeni müşteri hesabı açmak, müşteri girişi ve çıkışı yönetici oturumunu düşürmemeli; çerezler kalıcı olmalı.
   python tests/wp-e2e/oturum.py   (demo açık olmalı: baslat.bat). Açtığı deneme müşterilerini sonunda siler."""
import re, sys, time
from pathlib import Path
from playwright.sync_api import sync_playwright

sys.stdout.reconfigure(encoding="utf-8")
WP = "http://127.0.0.1:8090"
REPO = Path(__file__).resolve().parents[2]
line = next(l for l in (REPO / ".test-runs/wp-demo-hesaplar.txt").read_text(encoding="utf-8-sig").splitlines() if l.startswith("wordpress_yonetici="))
ADMIN, PW = re.match(r"wordpress_yonetici=(\S+)\s+sifre=(\S+)", line).groups()
fails = []


def check(name, ok, info=""):
    print(("GEÇTİ  " if ok else "KALDI  ") + name + (f"  ({info})" if info else ""))
    if not ok:
        fails.append(name)


def admin_ok(page):
    page.goto(WP + "/wp-admin/admin.php?page=helpnest", wait_until="domcontentloaded")
    return "wp-login" not in page.url and page.locator("#adminmenu").count() > 0


def register(page, user):
    page.goto(WP + "/my-account/", wait_until="domcontentloaded")
    page.fill("#reg_username", user)
    page.fill("#reg_password", "deneme-" + user)
    page.click("button[name=register]")
    page.wait_for_load_state("domcontentloaded")


with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge")
    ctx = b.new_context(locale="tr-TR")
    ctx.set_default_timeout(90000)
    admin, shop = ctx.new_page(), ctx.new_page()
    admin.goto(WP + "/wp-login.php")
    admin.fill("#user_login", ADMIN); admin.fill("#user_pass", PW)
    admin.click("#wp-submit"); admin.wait_for_load_state("domcontentloaded")
    check("yönetici girişi", admin_ok(admin))

    users = [f"oturum{int(time.time())}{x}" for x in "ab"]
    try:
        # Yönetici açıkken mağazada kayıt formu doğrudan görünmeli (önce çıkış yapmak gerekmemeli).
        shop.goto(WP + "/my-account/", wait_until="domcontentloaded")
        free = shop.locator("#reg_username").count() > 0
        check("yönetici girişliyken mağazada kayıt formu açık", free)
        if not free:
            shop.locator("a[href*='customer-logout']").first.click()
            shop.wait_for_load_state("domcontentloaded")
        for i, u in enumerate(users, 1):
            register(shop, u)
            check(f"{i}. müşteri hesabı açıldı ve girişli", shop.locator("a[href*='customer-logout']").count() > 0)
            check(f"{i}. kayıttan sonra yönetici oturumu duruyor", admin_ok(admin))
            token = shop.evaluate("""async()=>{const n=(document.documentElement.innerHTML.match(/"restNonce":"(\\w+)"/)||[])[1]||'';
                const r=await fetch('/?rest_route=/helpnest/v1/customer-token',{headers:{'X-WP-Nonce':n}});return (await r.json()).token||''}""")
            check(f"{i}. müşteri sohbet anahtarı alıyor", len(token) > 20)
            shop.goto(WP + "/my-account/", wait_until="domcontentloaded")
            shop.locator("a[href*='customer-logout']").first.click()
            shop.wait_for_load_state("domcontentloaded")
            shop.goto(WP + "/my-account/", wait_until="domcontentloaded")
            check(f"{i}. müşteri çıkışı çalışıyor", shop.locator("#reg_username").count() > 0)
            check(f"{i}. müşteri çıkışından sonra yönetici oturumu duruyor", admin_ok(admin))

        api = []
        admin.on("response", lambda r: api.append((r.status, r.url)) if "helpnest" in r.url and ("rest_route" in r.url or "wp-json" in r.url) else None)
        for pg in ["helpnest", "helpnest-inbox", "helpnest-returns", "helpnest-train", "helpnest-insights", "wc-orders"]:
            admin.goto(f"{WP}/wp-admin/admin.php?page={pg}", wait_until="load"); admin.wait_for_timeout(2500)
        bad = [x for x in api if x[0] in (401, 403)]
        check("yönetim ekranlarının istekleri yetkili", len(api) > 0 and not bad, f"{len(api)} istek, {len(bad)} reddedilen")

        users_login = [c for c in ctx.cookies(WP + "/wp-admin/") if c["name"].startswith("wordpress_") and "test" not in c["name"]]
        days = [(c["expires"] - time.time()) / 86400 if c["expires"] > 0 else 0 for c in users_login]
        check("yönetici çerezi uzun ömürlü", bool(days) and min(days) > 300, f"{min(days or [0]):.0f} gün")
        # Tarayıcı kapanıp açılınca (oturum çerezleri düşer, kalıcılar kalır) giriş sürmeli.
        st = ctx.storage_state(); st["cookies"] = [c for c in st["cookies"] if c["expires"] > 0]
        again = b.new_context(storage_state=st); again.set_default_timeout(90000)
        check("tarayıcı kapanıp açılınca yönetici girişli", admin_ok(again.new_page()))
    finally:
        if admin_ok(admin):
            for u in users:
                admin.goto(f"{WP}/wp-admin/users.php?s={u}", wait_until="domcontentloaded")
                a = admin.locator("a.submitdelete")
                if a.count():
                    admin.goto(WP + "/wp-admin/" + a.first.get_attribute("href").split("/wp-admin/")[-1], wait_until="domcontentloaded")
                    admin.click("#submit"); admin.wait_for_load_state("domcontentloaded")
        else:
            print("UYARI: deneme müşterileri silinemedi:", ", ".join(users))
    b.close()
print(f"\n{'HEPSİ GEÇTİ' if not fails else str(len(fails)) + ' KONTROL KALDI'}")
sys.exit(bool(fails))
