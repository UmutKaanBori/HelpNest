"""Bağlı sitede yönetim ekranlarının ekran görüntüleri (Gelen kutusu dahil). e2e.py --keep sonrası çalıştırılır."""
import re, sys
from pathlib import Path
from playwright.sync_api import sync_playwright

wp = "http://127.0.0.1:8090"; out = Path(sys.argv[1] if len(sys.argv) > 1 else ".test-runs/wp-e2e-keep")
creds = dict(l.split("=", 1) for l in Path(".test-runs/wp-admin.txt").read_text(encoding="utf-8-sig").splitlines() if "=" in l)
with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge"); pg = b.new_page(viewport={"width": 1366, "height": 900})
    pg.goto(wp + "/wp-login.php"); pg.fill("#user_login", creds["kullanici"]); pg.fill("#user_pass", creds["sifre"]); pg.click("#wp-submit")
    pg.wait_for_url(re.compile(".*/wp-admin/.*"))
    pg.goto(wp + "/wp-admin/admin.php?page=helpnest-inbox"); pg.wait_for_selector("#helpnest-inbox table")
    first = pg.locator("#helpnest-inbox [data-t]").first
    if first.count():
        first.click(); pg.wait_for_selector(".helpnest-msgs")
    pg.screenshot(path=str(out / "9-gelen-kutusu.png"), full_page=True)
    pg.goto(wp + "/wp-admin/admin.php?page=helpnest-setup"); pg.wait_for_selector("#helpnest-setup-status table")
    pg.screenshot(path=str(out / "10-kurulum-bagli.png"), full_page=True)
    b.close()
print("ok")
