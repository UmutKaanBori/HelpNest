// k6 senaryosu (Prompt 11): dakikada 1.000 widget mesajı, %10 katalog aracı. Bu bilgisayarda k6 kurulu değildi;
// ölçüm tests/LoadTest.cs (aynı senaryo, C#) ile yapıldı. Kullanım:
//   k6 run -e BASE=https://helpnest.example -e KEYS=HN-...,HN-... loadtest/k6-widget-chat.js
// KEYS: politika PDF'i yüklenmiş mağazaların widget anahtarları (50 mağaza önerilir).
import http from "k6/http";
import { check } from "k6";

const BASE = __ENV.BASE || "http://127.0.0.1:5095";
const KEYS = (__ENV.KEYS || "").split(",").filter(Boolean);
const TOOL = ["Domates var mı?", "Muz fiyatı ne kadar?", "Elma stokta mı?"];
const POLICY = ["İade süresi kaç gün?", "Kaç TL üzeri kargo ücretsiz?", "Hangi ödeme yöntemleri var?", "Kargo ne kadar sürer?", "Ürünü nasıl iade ederim?"];

export const options = {
  scenarios: {
    chat: { executor: "constant-arrival-rate", rate: 1000, timeUnit: "1m", duration: "2m", preAllocatedVUs: 50, maxVUs: 300 },
  },
  thresholds: { http_req_failed: ["rate<0.01"], "http_req_duration{kind:policy}": ["p(95)<1000"], "http_req_duration{kind:tool}": ["p(95)<1000"] },
};

export function setup() {
  if (KEYS.length === 0) throw new Error("KEYS gerekli");
  const tickets = {};
  for (const key of KEYS) {
    tickets[key] = [];
    for (let i = 0; i < 10; i++) {
      const r = http.post(`${BASE}/api/widget/start`, JSON.stringify({ key }), { headers: { "Content-Type": "application/json" } });
      tickets[key].push(r.json("ticketId"));
    }
  }
  return { tickets };
}

export default function (data) {
  const key = KEYS[Math.floor(Math.random() * KEYS.length)];
  const ticketId = data.tickets[key][Math.floor(Math.random() * 10)];
  const tool = Math.random() < 0.1;
  const message = tool ? TOOL[Math.floor(Math.random() * TOOL.length)] : POLICY[Math.floor(Math.random() * POLICY.length)];
  const r = http.post(`${BASE}/api/widget/chat`, JSON.stringify({ key, ticketId, message }),
    { headers: { "Content-Type": "application/json" }, tags: { kind: tool ? "tool" : "policy" } });
  check(r, { "2xx": (x) => x.status >= 200 && x.status < 300 });
}
