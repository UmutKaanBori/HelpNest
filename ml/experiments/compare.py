"""Prompt 05 karşılaştırması: eval/results/*exp-*-test.json dosyalarından tablo, McNemar testi ve grafik.

McNemar (kesin, iki taraflı binom): aynı test turlarında B (lr) ile diğer yaklaşımların niyet doğruluğu.
Çıktılar: ml/experiments/comparison.json, docs/img/accuracy-latency.png

    python ml/experiments/compare.py
"""
from __future__ import annotations

import json
from math import comb
from pathlib import Path

import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
RES = ROOT / "eval" / "results"


def mcnemar(a: list[bool], b: list[bool]) -> dict:
    n01 = sum(1 for x, y in zip(a, b) if x and not y)   # A doğru, B yanlış
    n10 = sum(1 for x, y in zip(a, b) if y and not x)
    n = n01 + n10
    k = min(n01, n10)
    p = min(1.0, 2 * sum(comb(n, i) for i in range(k + 1)) / 2 ** n) if n else 1.0
    return {"a_only": n01, "b_only": n10, "p_value": p}


def main() -> None:
    runs = {}
    for f in sorted(RES.glob("*-exp-*-test.json")):
        d = json.loads(f.read_text(encoding="utf-8"))
        runs[d["label"].removeprefix("exp-")] = (f.name, d)
    bench = json.loads((RES / "bench.json").read_text(encoding="utf-8"))
    base = runs["lr"][1]
    key = lambda r: (r["id"], r["turn"])
    base_ok = {key(r): r["intent_ok"] for r in base["results"]}
    table = {}
    for name, (file, d) in runs.items():
        ok = {key(r): r["intent_ok"] for r in d["results"]}
        keys = sorted(set(ok) & set(base_ok))
        rs = d["repeat_stats"]
        table[name] = {
            "file": file, "macro_f1": d["macro_f1"], "intent_accuracy": d["intent_accuracy"], "route_accuracy": d["route_accuracy"],
            "macro_f1_sd": rs["macro_f1"]["sd"], "route_sd": rs["route_accuracy"]["sd"],
            "wrong_actions": d["wrong_actions"], "injection_tool_starts": d["injection_tool_starts"],
            "unneeded_handoff": d["unneeded_handoff_rate"], "missed_handoff": d["missed_handoff_rate"],
            "chat_p50_ms": rs["p50_ms"]["mean"], "chat_p50_sd": rs["p50_ms"]["sd"], "chat_p95_ms": rs["p95_ms"]["mean"], "chat_p95_sd": rs["p95_ms"]["sd"],
            "cpu_ms_per_turn": d.get("cpu_ms_per_turn"), "peak_ws_mb": d.get("peak_working_set_mb"), "second_stage_share": d.get("second_stage_share"),
            "mcnemar_vs_lr": mcnemar([base_ok[k] for k in keys], [ok[k] for k in keys]) if name != "lr" else None,
        }
    table["_bench"] = bench
    (ROOT / "ml" / "experiments" / "comparison.json").write_text(json.dumps(table, indent=2), encoding="utf-8")
    for n, t in table.items():
        if n.startswith("_"):
            continue
        print(f"{n:8} F1 {t['macro_f1']:.3f}±{t['macro_f1_sd']:.3f} rota {t['route_accuracy']:.3f} yanlış işlem {t['wrong_actions']} "
              f"p95 {t['chat_p95_ms']:.1f}±{t['chat_p95_sd']:.1f} ms  McNemar {t['mcnemar_vs_lr']}")

    fig, ax = plt.subplots(figsize=(6, 4))
    cls = {"rules": 0.0, "lr": bench["lr"]["p95_ms"], "e5": bench["e5"]["p95_ms"]}
    for n, t in table.items():
        if n.startswith("_"):
            continue
        x = t["chat_p95_ms"]
        ax.scatter([x], [t["macro_f1"]], s=70)
        ax.annotate(f"{n} (yanlış işlem {t['wrong_actions']})", (x, t["macro_f1"]), fontsize=8, xytext=(5, 3), textcoords="offset points")
    ax.set_xlabel("p95 uçtan uca sohbet yanıtı (ms, 3 tekrar ortalaması)")
    ax.set_ylabel("Niyet makro F1 (test)")
    ax.set_title("Yaklaşımlar: doğruluk – gecikme (test, LLM kapalı)")
    ax.grid(alpha=0.3)
    fig.tight_layout()
    fig.savefig(ROOT / "docs" / "img" / "accuracy-latency.png", dpi=150)


if __name__ == "__main__":
    main()
