"""Demo mağaza için SENTETİK görüşme geçmişi (soru eğilimleri ekranının canlı kipte dolması için). Müşteri adı "Örnek müşteri (sentetik)".
10 hafta boyunca 8 konuda günlük mesajlar (ml/intent/data/v1/train.jsonl'deki kalıplardan) ve "Kapıda ödeme" konusunda son haftada bilinçli artış
(çoğu cevapsız). HelpNest veritabanına doğrudan yazar; yalnızca yerel demo kurulumunda kullanılır.
Kullanım: python tools/wp-dev/demo/gecmis_uret.py <helpnest.db> [--store ID]
"""
import argparse, json, random, sqlite3, sys, uuid
from datetime import datetime, timedelta
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
TOPICS = {"create_order": 3.0, "cancel_order": 1.2, "policy_question": 1.6, "change_address": 0.8, "product_price": 1.0, "create_return": 0.9, "order_status": 0.6}
KAPIDA = ["kapıda ödeme var mı", "teslimatta nakit ödeyebilir miyim", "kapıda kartla ödeme yapılıyor mu", "kapıda ödeme seçeneği yok mu", "kurye gelince nakit verebilir miyim", "kapıda kredi kartı geçiyor mu"]

def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(); ap.add_argument("db"); ap.add_argument("--store", type=int); ap.add_argument("--seed", type=int, default=3); a = ap.parse_args()
    rnd = random.Random(a.seed)
    pool = {}
    for l in (ROOT / "ml" / "intent" / "data" / "v1" / "train.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(l)
        if r["intent"] in TOPICS and 12 <= len(r["text"]) <= 70 and not any(ch.isdigit() for ch in r["text"]): pool.setdefault(r["intent"], []).append(r["text"])
    c = sqlite3.connect(a.db)
    store = a.store or c.execute("select id from stores where widget_key not like 'PENDING%' order by id desc limit 1").fetchone()[0]
    now = datetime.now(); n = 0
    def add(text, when, unanswered):
        nonlocal n
        tid = uuid.uuid4().hex[:12]; ts = when.strftime("%Y-%m-%d %H:%M:%S")
        c.execute("insert into tickets(id,store_id,customer_name,state,created_at,updated_at) values(?,?,?,?,?,?)", (tid, store, "Örnek müşteri (sentetik)", "AI", ts, ts))
        c.execute("insert into ticket_messages(ticket_id,sender,message,created_at) values(?,?,?,?)", (tid, "Müşteri", text, ts))
        c.execute("insert into ticket_messages(ticket_id,sender,message,created_at) values(?,?,?,?)", (tid, "NestAI", "Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem." if unanswered else "Tamam, yardımcı olayım.", ts)); n += 1
    for off in range(70):
        day = now - timedelta(days=off)
        for topic, rate in TOPICS.items():
            k = int(rnd.gauss(rate, rate ** .5 * 0.8)) if rate else 0
            for _ in range(max(0, k)): add(rnd.choice(pool[topic]), day.replace(hour=rnd.randint(8, 22), minute=rnd.randint(0, 59)), rnd.random() < 0.05)
        kap = rnd.choice([0, 0, 1]) if off >= 7 else rnd.choice([1, 2, 3])
        for _ in range(kap): add(rnd.choice(KAPIDA), day.replace(hour=rnd.randint(8, 22), minute=rnd.randint(0, 59)), rnd.random() < 0.7)
    c.commit()
    print(f"{n} sentetik görüşme eklendi (mağaza {store})")

if __name__ == "__main__":
    main()
