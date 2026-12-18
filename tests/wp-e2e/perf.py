"""Vitrin sayfa hızı: widget açık / kapalı (Playwright + Edge, yerel). Lighthouse kurulu olmadığı için tarayıcının kendi
Performance API ölçümleri kullanılır: FCP, LCP, DOMContentLoaded, load ve uzun görevlerin toplamı (TBT benzeri).
Kullanım: python tests/wp-e2e/perf.py --label acik|kapali [--runs 7]
"""
import argparse, json, statistics
from pathlib import Path
from playwright.sync_api import sync_playwright

ap = argparse.ArgumentParser(); ap.add_argument("--wp", default="http://127.0.0.1:8090"); ap.add_argument("--label", required=True); ap.add_argument("--runs", type=int, default=7)
a = ap.parse_args()
JS = """() => new Promise(res => {
  let lcp = 0, longTasks = 0;
  new PerformanceObserver(l => { for (const e of l.getEntries()) lcp = e.startTime; }).observe({type: 'largest-contentful-paint', buffered: true});
  new PerformanceObserver(l => { for (const e of l.getEntries()) longTasks += Math.max(0, e.duration - 50); }).observe({type: 'longtask', buffered: true});
  setTimeout(() => {
    const n = performance.getEntriesByType('navigation')[0], fcp = performance.getEntriesByName('first-contentful-paint')[0];
    res({fcp: fcp ? fcp.startTime : null, lcp, dcl: n.domContentLoadedEventEnd, load: n.loadEventEnd, tbt: longTasks,
         widget: !!document.querySelector("script[src*='widget.js']"), bytes: performance.getEntriesByType('resource').reduce((s, r) => s + (r.transferSize || 0), 0) + n.transferSize});
  }, 1500);
})"""
rows = []
with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge")
    for i in range(a.runs + 1):
        ctx = b.new_context(viewport={"width": 1366, "height": 900}); pg = ctx.new_page()
        pg.goto(a.wp + "/", wait_until="load"); r = pg.evaluate(JS); ctx.close()
        if i > 0: rows.append(r)  # ilk koşu ısınma (opcache)
    b.close()
med = {k: round(statistics.median([r[k] for r in rows if r[k] is not None]), 1) for k in ("fcp", "lcp", "dcl", "load", "tbt", "bytes")}
med["widget"] = rows[0]["widget"]; med["runs"] = len(rows)
out = Path("eval/results/wp-perf.json"); data = json.loads(out.read_text(encoding="utf-8")) if out.exists() else {}
data[a.label] = med; data["note"] = "Yerel PHP dahili sunucusu, Edge, önbelleksiz yeni bağlam; medyan. Lighthouse değil."
out.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
print(a.label, med)
