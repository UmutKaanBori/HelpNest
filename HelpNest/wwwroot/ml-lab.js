/* ML lab: live model playgrounds, explanations and threshold calibration; plus the overview page. */
const lab = { overview: null, threshold: 0.8, lastVision: null, wired: false };

const PRODUCE_LIST = ["tomato", "carrot", "cucumber", "potato", "orange", "apple", "banana", "bellpepper", "bittergourd", "mango", "okra", "strawberry"];

async function fetchOverview() {
  lab.overview = await hnApi("/api/ml/overview");
  lab.threshold = lab.overview.threshold;
  return lab.overview;
}

/* ================= Overview page ================= */
async function loadOverview() {
  const o = await fetchOverview();
  const s = hnState.dashboard?.stats || {};
  const total = s.totalTickets || 0;
  const ai = s.aiResolved || 0;
  const esc_ = s.escalated || 0;
  $("#ov-funnel").innerHTML = `
    <div class="card-head"><div><h3>Destek hunisi</h3><p>Müşteri konuşmaları nereye gidiyor?</p></div>${UI.ring(total ? ai / total : 0, total ? UI.pct(ai / total) : "–")}</div>
    <div class="funnel">
      <div class="funnel-row"><span>Tüm görüşmeler</span><div class="meter info"><span style="width:${total ? 100 : 0}%"></span></div><strong>${total}</strong></div>
      <div class="funnel-row"><span>Asistan çözdü</span><div class="meter"><span style="width:${total ? (ai / total) * 100 : 0}%"></span></div><strong>${ai}</strong></div>
      <div class="funnel-row"><span>Temsilciye gitti</span><div class="meter warn"><span style="width:${total ? (esc_ / total) * 100 : 0}%"></span></div><strong>${esc_}</strong></div>
    </div>
    <p class="tiny muted mt-2">Temsilciye giden her konuşma, asistanın öğrenmesi gereken bir boşluğa işaret eder. Sık gelen soruları SSS'ye ekleyin.</p>
    ${s.activeQueue ? `<button class="btn btn-soft btn-sm mt-2" data-go="tickets" type="button">${s.activeQueue} bekleyen talebe git →</button>` : ""}`;

  const r = o.returns || [];
  const auto = r.filter((x) => x.karar === "ONAYLANDI" && !x.insan_inceledi).length;
  const humanOk = r.filter((x) => x.karar === "ONAYLANDI" && x.insan_inceledi).length;
  const rejected = r.filter((x) => x.karar === "REDDEDILDI").length;
  const pending = r.filter((x) => x.karar === "INCELEMEDE").length;
  const avg = r.length ? r.reduce((a, x) => a + (x.guven || 0), 0) / r.length : 0;
  $("#ov-returns").innerHTML = `
    <div class="card-head"><div><h3>Görsel iade otomasyonu</h3><p>Model + kurallar ile otomatik sonuçlanan iadeler</p></div>${UI.ring(r.length ? auto / r.length : 0, r.length ? UI.pct(auto / r.length) : "–")}</div>
    <div class="metric-grid">
      <div class="metric"><span>Toplam talep</span><strong>${r.length}</strong></div>
      <div class="metric"><span>Otomatik onay</span><strong>${auto}</strong></div>
      <div class="metric"><span>Temsilci onayı</span><strong>${humanOk}</strong></div>
      <div class="metric"><span>Reddedilen</span><strong>${rejected}</strong></div>
      <div class="metric ${pending ? "bad" : ""}"><span>Bekleyen</span><strong>${pending}</strong></div>
      <div class="metric"><span>Ort. model güveni</span><strong>${r.length ? UI.pct(avg) : "–"}</strong></div>
    </div>
    <div class="row mt-2" style="gap:8px">
      ${pending ? `<button class="btn btn-soft btn-sm" data-go="returns" type="button">İncelemeye git →</button>` : ""}
      <button class="btn btn-ghost btn-sm" data-go="lab" type="button">Eşiği kalibre et →</button>
    </div>`;
  const badge = $("#hn-returns-badge");
  badge.textContent = String(pending);
  badge.classList.toggle("hot", pending > 0);

  $("#ov-models").innerHTML = modelCards(o);
}

function modelCards(o) {
  const st = hnState.store || {};
  const cards = (o.models || []).map((m) => `
    <div class="card model-card">
      <div class="row-between"><strong>${esc(m.title)}</strong><span class="badge ${m.present ? "badge-green" : "badge-red"}"><span class="dot"></span>${m.present ? "Yüklü" : "Eksik"}</span></div>
      <div class="small text-2">${esc(m.task)}</div>
      <dl class="kv"><dt>Girdi</dt><dd>${esc(m.input)}</dd><dt>Dosya</dt><dd class="mono tiny">${esc(m.name)} · ${m.sizeMb} MB</dd><dt>Çalışma</dt><dd>ONNX Runtime · CPU</dd></dl>
    </div>`);
  cards.unshift(`
    <div class="card model-card">
      <div class="row-between"><strong>Destek asistanı modeli</strong><span class="badge badge-green"><span class="dot"></span>Eğitildi</span></div>
      <div class="small text-2">Politika metinleri ve SSS'den öğrenilen niyet sınıflandırıcısı</div>
      <dl class="kv"><dt>Mimari</dt><dd>TF-IDF + softmax</dd><dt>Örnek</dt><dd>${esc(st.modelSamples ?? "–")} soru</dd><dt>Bilgi tabanı</dt><dd>${esc(st.pdfChunkCount ?? 0)} PDF parçası</dd></dl>
    </div>`);
  return cards.join("");
}

/* ================= Lab ================= */
async function loadLab() {
  const o = await fetchOverview();
  $("#lab-model-cards").innerHTML = modelCards(o);
  $("#calib-current").textContent = `Mevcut eşik ${UI.pct(o.threshold)}`;
  renderCalibration(o.threshold);
  if (!lab.wired) wireLab();
  if (lab.lastVision) renderVision(lab.lastVision);
}

function wireLab() {
  lab.wired = true;
  UI.dropzone($("#lab-dropzone"), analyzeLabPhoto);

  const samples = ["İade süresi kaç gün?", "Kaç TL üstü kargo bedava?", "Siparişimi iptal edebilir miyim?", "Adresimi değiştirmek istiyorum", "Kampanya var mı?", "Kuryeyle kavga ettik"];
  $("#lab-sample-questions").innerHTML = samples.map((q) => `<button class="chip" type="button" data-q="${esc(q)}">${esc(q)}</button>`).join("");
  $("#lab-sample-questions").onclick = (e) => {
    const b = e.target.closest("[data-q]");
    if (!b) return;
    $("#test-question-input").value = b.dataset.q;
    $("#hn-form-test-model").requestSubmit();
  };
  $("#hn-form-test-model").onsubmit = testPolicyModel;

  $("#lab-vision-result").addEventListener("change", (e) => {
    if (e.target.id === "lab-expected") renderVision(lab.lastVision);
  });
}

async function analyzeLabPhoto(file) {
  const box = $("#lab-vision-result");
  box.innerHTML = `<div class="skeleton" style="height:80px"></div><div class="skeleton" style="height:140px"></div>`;
  try {
    const fd = new FormData();
    fd.append("foto", file);
    lab.lastVision = await hnApi("/api/ml/vision/analyze", { method: "POST", body: fd });
    renderVision(lab.lastVision);
  } catch (err) {
    box.innerHTML = `<div class="note error"><span>✕</span><span>${esc(err.message)}</span></div>`;
  }
}

function renderVision(a) {
  const box = $("#lab-vision-result");
  if (!a) return;
  if (!a.modelOk) {
    box.innerHTML = `<div class="note error"><span>✕</span><span>${esc(a.message)}</span></div>`;
    return;
  }
  const expected = $("#lab-expected")?.value || a.product;
  const threshold = lab.threshold;
  const match = a.product === expected;
  const would = match && a.rotten && a.confidence >= threshold;
  const checks = [
    { title: "Ürün eşleşmesi", passed: match, detail: match ? `Fotoğraf ${PRODUCE_TR[expected] || expected} ile uyumlu.` : `Fotoğrafta ${a.productTr} görünüyor, beklenen ${PRODUCE_TR[expected] || expected}.` },
    { title: "Bozulma tespiti", passed: a.rotten, detail: a.rotten ? "En olası sınıf bozulmuş ürün." : "En olası sınıf sağlam ürün." },
    { title: "Model güveni", passed: a.confidence >= threshold, detail: `${UI.pct(a.confidence, 1)} — eşik ${UI.pct(threshold)}` },
  ];
  const q = a.quality;
  box.innerHTML = `
    <div class="verdict">
      ${UI.ring(a.confidence, UI.pct(a.confidence), a.rotten ? "var(--warn)" : "var(--accent)")}
      <div class="grow">
        <h4>${esc(a.productTr)} · ${a.rotten ? "bozulmuş" : "sağlam"}</h4>
        <div class="tiny muted">En olası sınıf <span class="mono">${esc(a.label)}</span> · ${a.latencyMs} ms</div>
      </div>
    </div>

    <div>
      <div class="row-between small"><span class="muted">Bozulma olasılığı (tüm bozuk sınıfların toplamı)</span><strong>${UI.pct(a.rotProbability, 1)}</strong></div>
      <div class="meter ${a.rotProbability > 0.5 ? "warn" : ""} mt-1"><span style="width:${a.rotProbability * 100}%"></span></div>
    </div>

    <div class="grid-2">
      <div><div class="section-title">Ürün (sınıflar birleştirilmiş)</div><div class="mt-1">${UI.bars(a.products.map((p) => ({ label: p.productTr, value: p.p })))}</div></div>
      <div><div class="section-title">İlk 5 sınıf</div><div class="mt-1">${UI.bars(a.top.map((c) => ({ label: `${c.productTr} · ${c.rotten ? "bozuk" : "sağlam"}`, value: c.p, tone: c.rotten ? "warn" : "" })))}</div></div>
    </div>

    <div class="metric-grid">
      <div class="metric ${a.uncertainty > 0.5 ? "bad" : ""}"><span>Belirsizlik (entropi)</span><strong>${UI.pct(a.uncertainty)}</strong></div>
      <div class="metric ${q.brightness < 55 || q.brightness > 225 ? "bad" : ""}"><span>Parlaklık</span><strong>${q.brightness}</strong></div>
      <div class="metric ${q.contrast < 18 ? "bad" : ""}"><span>Kontrast</span><strong>${q.contrast}</strong></div>
      <div class="metric ${q.sharpness < 40 ? "bad" : ""}"><span>Netlik (Laplace)</span><strong>${Math.round(q.sharpness)}</strong></div>
    </div>
    ${q.issues.length ? `<div class="note warn small"><span>📷</span><span>${q.issues.map(esc).join(" ")}</span></div>` : ""}

    <div class="card-sub stack-sm">
      <div class="row-between wrap">
        <strong class="small">Bu fotoğrafla iade gelseydi?</strong>
        <label class="row small" style="gap:6px">Sipariş edilen
          <select id="lab-expected" style="width:auto;padding:4px 8px">${PRODUCE_LIST.map((p) => `<option value="${p}" ${p === expected ? "selected" : ""}>${PRODUCE_TR[p]}</option>`).join("")}</select>
        </label>
      </div>
      ${UI.checklist(checks)}
      <div class="note ${would ? "ok" : "warn"} small"><span>${would ? "✓" : "→"}</span><span>${would ? "Diğer kurallar (süre, ödeme) da sağlanırsa <strong>otomatik onaylanır</strong>." : "<strong>Temsilci incelemesine</strong> gider."}</span></div>
    </div>`;
}

/** The model keeps both a Turkish and an ASCII-folded copy of each word ("kaç"/"kac"); show one. */
function dedupeTerms(terms) {
  const fold = (s) => s.toLocaleLowerCase("tr").replace(/ç/g, "c").replace(/ğ/g, "g").replace(/ı/g, "i").replace(/ö/g, "o").replace(/ş/g, "s").replace(/ü/g, "u");
  const seen = new Map();
  for (const t of terms) {
    const k = fold(t.term);
    const prev = seen.get(k);
    if (!prev) seen.set(k, { ...t });
    else { prev.score += t.score; if (t.term.length && /[çğıöşü]/.test(t.term)) prev.term = t.term; }
  }
  return [...seen.values()].sort((a, b) => b.score - a.score);
}

async function testPolicyModel(e) {
  e.preventDefault();
  const box = $("#hn-test-result");
  box.classList.remove("hidden");
  box.innerHTML = `<div class="skeleton" style="height:90px"></div>`;
  try {
    const res = await hnApi("/api/model/test", { method: "POST", json: { question: $("#test-question-input").value.trim() } });
    const x = res.explain || {};
    const verdict = res.escalate
      ? `<div class="note warn"><span>🧑‍💼</span><span><strong>Temsilciye aktarılır.</strong> ${esc(res.reason)}</span></div>`
      : `<div class="note ok"><span>✓</span><span><strong>${esc(res.categoryTitle)}</strong> · güven ${UI.pct(res.confidence)}<br/>${esc(res.answer)}</span></div>`;
    box.innerHTML = `
      <div class="stack">
        ${verdict}
        ${x.classes?.length ? `<div><div class="section-title">Sınıf olasılıkları (softmax)</div><div class="mt-1">${UI.bars(x.classes.map((c) => ({ label: c.title, value: c.p, tone: c.escalate ? "warn" : "" })))}</div></div>` : ""}
        ${x.terms?.length ? `<div><div class="section-title">Kararı etkileyen kelimeler</div><div class="terms mt-1">${dedupeTerms(x.terms).map((t) => `<span class="term">${esc(t.term)} <small>+${t.score.toFixed(2)}</small></span>`).join("")}</div></div>` : ""}
        <p class="tiny muted">${x.matchedFeatures ?? 0}/${x.totalFeatures ?? 0} öznitelik model dağarcığında bulundu. Güven, softmax olasılığı ile sınıf merkezine kosinüs benzerliğinin birleşimidir; eşik altında kalırsa soru temsilciye gider.</p>
      </div>`;
  } catch (err) {
    box.innerHTML = `<div class="note error"><span>✕</span><span>${esc(err.message)}</span></div>`;
  }
}

/* ================= Threshold calibration ================= */
function calibrationAt(t, returns) {
  // Only returns where the model saw the ordered product as spoiled are affected by the threshold.
  const eligible = returns.filter((r) => r.ai_tahmin === `rotten${r.beklenen}`);
  const labeled = eligible.filter((r) => r.insan_inceledi && (r.karar === "ONAYLANDI" || r.karar === "REDDEDILDI"));
  const auto = eligible.filter((r) => r.guven >= t).length;
  const falseAuto = labeled.filter((r) => r.karar === "REDDEDILDI" && r.guven >= t).length;
  const missed = labeled.filter((r) => r.karar === "ONAYLANDI" && r.guven < t).length;
  const rejectedLabeled = labeled.filter((r) => r.karar === "REDDEDILDI").length;
  return {
    eligible: eligible.length, labeled: labeled.length, auto, falseAuto, missed,
    autoRate: returns.length ? auto / returns.length : 0,
    riskRate: rejectedLabeled ? falseAuto / rejectedLabeled : 0,
  };
}

function renderCalibration(t) {
  const returns = lab.overview?.returns || [];
  const box = $("#lab-calibration");
  const c = calibrationAt(t, returns);
  const xs = [];
  for (let v = 0.5; v <= 1.0001; v += 0.01) xs.push(Number(v.toFixed(2)));
  const W = 560, H = 210, P = 34;
  const X = (v) => P + ((v - 0.5) / 0.5) * (W - P - 10);
  const Y = (v) => H - P + 8 - v * (H - P - 8);
  const line = (fn) => xs.map((v, i) => `${i ? "L" : "M"}${X(v).toFixed(1)},${Y(fn(calibrationAt(v, returns))).toFixed(1)}`).join(" ");
  const bins = Array.from({ length: 10 }, () => 0);
  returns.forEach((r) => { bins[Math.min(9, Math.floor((r.guven || 0) * 10))]++; });
  const maxBin = Math.max(1, ...bins);

  box.innerHTML = `
    <div class="calib">
      <div>
        <svg class="chart" viewBox="0 0 ${W} ${H}" preserveAspectRatio="none" role="img" aria-label="Eşiğe göre otomasyon ve risk">
          <g class="grid">${[0, 0.25, 0.5, 0.75, 1].map((g) => `<line x1="${P}" x2="${W - 10}" y1="${Y(g)}" y2="${Y(g)}" /><text x="4" y="${Y(g) + 4}">%${g * 100}</text>`).join("")}</g>
          ${[0.5, 0.6, 0.7, 0.8, 0.9, 1].map((v) => `<text x="${X(v) - 10}" y="${H - 6}">%${Math.round(v * 100)}</text>`).join("")}
          <path class="l-auto" d="${line((s) => s.autoRate)}" fill="none" stroke-width="2.5" />
          <path class="l-risk" d="${line((s) => s.riskRate)}" fill="none" stroke-width="2.5" />
          <line class="l-cur" x1="${X(t)}" x2="${X(t)}" y1="${Y(1)}" y2="${Y(0)}" />
        </svg>
        <div class="legend"><span><i style="background:var(--accent)"></i>Otomatik onaylanan iade oranı</span><span><i style="background:var(--warn)"></i>Temsilcinin reddettiği iadelerden yanlışlıkla otomatik onaylanacak oran</span></div>
        <div class="field mt-2">
          <label for="calib-slider">Eşik: <strong id="calib-val">${UI.pct(t)}</strong></label>
          <input id="calib-slider" type="range" min="0.5" max="1" step="0.01" value="${t}" />
        </div>
      </div>
      <div class="stack">
        <div class="metric-grid">
          <div class="metric"><span>Otomatik onaylanırdı</span><strong>${c.auto} / ${returns.length}</strong></div>
          <div class="metric ${c.falseAuto ? "bad" : ""}"><span>Hatalı otomatik onay</span><strong>${c.falseAuto}</strong></div>
          <div class="metric ${c.missed ? "bad" : ""}"><span>Gereksiz temsilci işi</span><strong>${c.missed}</strong></div>
          <div class="metric"><span>Etiketli örnek</span><strong>${c.labeled}</strong></div>
        </div>
        <div>
          <div class="section-title">Geçmiş iadelerde model güveni dağılımı</div>
          <div class="hist mt-1">${bins.map((b, i) => `<div class="${(i + 1) / 10 > t ? "above" : ""}" style="height:${(b / maxBin) * 100}%" title="%${i * 10}–%${(i + 1) * 10}: ${b} iade"></div>`).join("")}</div>
          <div class="hist-axis"><span>%0</span><span>%50</span><span>%100</span></div>
        </div>
        ${c.labeled < 5 ? `<div class="note small"><span>ℹ</span><span>Kalibrasyon için henüz az etiket var (${c.labeled}). Temsilciler iade inceledikçe bu grafik gerçek hata oranını gösterir.</span></div>` : ""}
        <button id="calib-apply" class="btn btn-primary" type="button" ${Math.abs(t - lab.overview.threshold) < 0.001 ? "disabled" : ""}>Bu eşiği uygula (${UI.pct(t)})</button>
      </div>
    </div>`;

  const slider = $("#calib-slider");
  slider.oninput = () => {
    $("#calib-val").textContent = UI.pct(Number(slider.value));
    clearTimeout(lab.calibTimer);
    lab.calibTimer = setTimeout(() => { renderCalibration(Number(slider.value)); $("#calib-slider").focus(); }, 60);
  };
  $("#calib-apply").onclick = async () => {
    const ok = await UI.confirm({ title: "Otomatik onay eşiği değişsin mi?", bodyHtml: `Yeni iadeler ${UI.pct(t)} ve üzeri güvenle otomatik onaylanır. Para kararlarını doğrudan etkiler.`, confirmText: "Uygula" });
    if (!ok) return;
    try {
      const p = await hnApi("/api/commerce/policy");
      await hnApi("/api/commerce/policy", { method: "PUT", json: { returnDays: p.returnDays, threshold: t, freeShipping: p.freeShipping, shipping: p.shipping, returnsEnabled: p.returnsEnabled } });
      lab.overview.threshold = t;
      lab.threshold = t;
      $("#calib-current").textContent = `Mevcut eşik ${UI.pct(t)}`;
      renderCalibration(t);
      if (lab.lastVision) renderVision(lab.lastVision);
      toast("Eşik güncellendi.");
    } catch (err) { toast(err.message, true); }
  };
}

/* Initial overview load right after login. */
document.addEventListener("DOMContentLoaded", () => {});
setTimeout(() => { if (hnState.token && hnState.view === "overview") loadOverview().catch(() => {}); }, 600);
