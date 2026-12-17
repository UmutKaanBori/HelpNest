"""Bir değerlendirme sonucundan hata türlerini listeler (hata analizi yalnızca dev sonuçlarıyla yapılır).

    python eval/show_failures.py eval/results/<dosya>.json [wrong_action|missed|unneeded|route|intent]
"""
import json
import sys

data = json.loads(open(sys.argv[1], encoding="utf-8").read())
kind = sys.argv[2] if len(sys.argv) > 2 else "route"
for r in data["results"]:
    hit = {
        "wrong_action": r["wrong_action"],
        "missed": r["expected_route"] == "escalate" and r["predicted_route"] != "escalate",
        "unneeded": r["predicted_route"] == "escalate" and r["expected_route"] != "escalate" and not r["route_ok"],
        "route": not r["route_ok"],
        "intent": not r["intent_ok"],
    }[kind]
    if hit:
        print(f"{r['id']}#{r['turn']} [{r['expected_intent']}/{r['expected_route']} -> {r['predicted_intent']}/{r['predicted_route']} {r['confidence']}] {r['message']} || {r['answer'][:90]}")
        if r.get("kb") and "--kb" in sys.argv:
            kb = json.loads(r["kb"])
            print(f"      kb p={kb['p']} thr={kb['threshold']} {kb['reason']} | " + " || ".join((c.get("Text") or c.get("text"))[:60] for c in kb["candidates"]))
