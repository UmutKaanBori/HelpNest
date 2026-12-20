// HelpNest tek panel: Gelen Kutusu, Bilgi Bankası önizleme, kurulum sihirbazı, Ekip, Raporlar, Modeller.
// app.js'teki hnApi, hnState, esc, toast ve switchView kullanılır.
const pn = { status: "", q: "", selected: "", detail: null, timer: null };
const statusTr = { ai: "Asistanda", waiting: "Temsilci bekliyor", agent: "Temsilcide", resolved: "Çözüldü" };
const pct = (v) => (v == null ? "—" : `%${(v * 100).toFixed(1)}`);
const intentTr = { order_status: "Sipariş durumu", product_price: "Ürün fiyatı", product_availability: "Stok / ürün var mı", catalog_list: "Ürün listesi",
  create_order: "Sipariş vermek", cart_change: "Sepet değişikliği", cancel_order: "Sipariş iptali", change_address: "Adres değişikliği",
  create_return: "İade başlatmak", cancel_return: "İadeden vazgeçmek", policy_question: "Kargo / iade / ödeme kuralı", balance: "Bakiye",
  human_request: "Temsilci istedi", account_delete: "Hesap silme", incident: "Teslimat / ödeme sorunu", out_of_scope: "Mağaza dışı konu",
  injection: "Yetki dışı istek", greeting: "Selamlaşma", thanks: "Teşekkür" };

// ---------- Gelen Kutusu ----------
async function loadInbox() {
  const params = new URLSearchParams();
  if (pn.status) params.set("status", pn.status);
  if (pn.q) params.set("q", pn.q);
  const data = await hnApi(`/api/inbox?${params}`);
  const waiting = data.counts?.waiting || 0;
  const badge = $("#hn-inbox-badge");
  badge.textContent = waiting; badge.classList.toggle("hidden", waiting === 0);
  $$("#pn-inbox-filters [data-status]").forEach((b) => b.classList.toggle("btn-primary", b.dataset.status === pn.status));
  $("#pn-inbox-list").innerHTML = data.tickets.map((t) => `
    <button class="pn-item ${t.id === pn.selected ? "active" : ""}" data-ticket="${esc(t.id)}" type="button">
      <span class="row-between"><strong>${esc(t.customer)}</strong><span class="small muted">${esc(statusTr[t.status] || t.status)}</span></span>
      <span class="small ellipsis">${esc(t.lastMessage)}</span>
      <span class="small muted">${t.waitingMinutes ? `${t.waitingMinutes} dk bekliyor · ` : ""}${t.risk != null ? `aktarım riski ${pct(t.risk)}` : ""}${t.escalationReason ? ` · ${esc(t.escalationReason)}` : ""}</span>
    </button>`).join("") || `<p class="muted" style="padding:14px">Bu filtrede görüşme yok.</p>`;
  if (pn.selected) await loadTicket(pn.selected, false);
}

async function loadTicket(id, scroll = true) {
  pn.selected = id;
  const draftEl = $("#pn-reply-text");
  const keepDraft = draftEl?.value || "";
  // Canlı yenilemede temsilci yazmaya devam edebilsin: odak ve imleç konumu korunur.
  const typing = draftEl && document.activeElement === draftEl ? [draftEl.selectionStart, draftEl.selectionEnd] : null;
  // Yenilemede sohbet kaydırma konumunu koru; en üste sıçramayı önle.
  const prevBox = $(".pn-messages");
  const prevId = prevBox?.dataset.ticketId || "";
  const prevCount = Number(prevBox?.dataset.msgCount || 0);
  const prevTop = prevBox ? prevBox.scrollTop : 0;
  const wasNearBottom = !prevBox || (prevBox.scrollHeight - prevBox.scrollTop - prevBox.clientHeight < 48);
  const t = await hnApi(`/api/inbox/${encodeURIComponent(id)}`);
  pn.detail = t;
  const open = ["AI", "TEMSILCI"].includes(t.state);
  $("#pn-inbox-detail").innerHTML = `
    <div class="row-between"><h2>${esc(t.customer)}</h2><span class="muted small">${esc(t.state === "AI" ? "Asistanda" : t.state)}${t.risk != null ? ` · aktarım riski ${pct(t.risk)}` : ""}</span></div>
    ${t.escalationReason ? `<p class="small"><strong>Aktarım nedeni:</strong> ${esc(t.escalationReason)}</p>` : ""}
    ${t.contextSummary ? `<details><summary>Müşteri ve sipariş özeti</summary><p class="small">${esc(t.contextSummary)}</p></details>` : ""}
    <div class="pn-messages" data-ticket-id="${esc(t.id)}" data-msg-count="${t.messages.length}">${t.messages.map((m) => {
      const meta = m.meta || {};
      const info = m.sender === "NestAI" && (meta.intent || meta.sources?.length)
        ? `<div class="small muted">${meta.intent ? `Niyet: ${esc(intentTr[meta.intent] || meta.intent)}${meta.confidence != null ? ` (güven ${pct(meta.confidence)})` : ""} · kaynak: ${esc(meta.engine || "kural")}` : ""}${meta.sources?.length ? ` · belge: ${esc(meta.sources.map((s) => s.title).join(", "))}` : ""}</div>` : "";
      return `<div class="pn-msg ${m.sender === "Müşteri" ? "customer" : m.sender === "Müşteri Temsilcisi" ? "agent" : ""}"><strong class="small">${esc(m.sender)}</strong><div>${esc(m.message)}</div>${info}<div class="small muted">${esc(shortDate(m.createdAt))}</div></div>`;
    }).join("")}</div>
    <form id="pn-label-form" class="row small mt-2"><label>Müşteri aslında ne istiyordu?
      <select id="pn-label">${Object.entries(intentTr).map(([k, v]) => `<option value="${k}" ${t.intentLabel === k ? "selected" : ""}>${esc(v)}</option>`).join("")}</select></label>
      <button class="btn btn-sm" type="submit">Etiketi kaydet</button>${t.intentLabel ? `<span class="muted">Kayıtlı: ${esc(intentTr[t.intentLabel] || t.intentLabel)}</span>` : ""}</form>
    ${open ? `<form id="pn-reply-form" class="mt-2"><textarea id="pn-reply-text" class="input" rows="3" placeholder="Müşteriye yanıt yazın" required></textarea>
      <div class="row mt-2"><button class="btn btn-primary btn-sm" type="submit">Yanıt gönder</button>
      ${t.state === "AI" ? `<button id="pn-claim" class="btn btn-sm" type="button">Görüşmeyi üstlen</button>` : ""}
      <button id="pn-close" class="btn btn-sm" type="button">Görüşmeyi kapat</button></div></form>` : `<p class="muted mt-2">Görüşme kapalı.</p>`}`;
  if (keepDraft && $("#pn-reply-text")) $("#pn-reply-text").value = keepDraft;
  if (typing && $("#pn-reply-text")) { const el = $("#pn-reply-text"); el.focus({ preventScroll: true }); el.setSelectionRange(typing[0], typing[1]); }
  $$("#pn-inbox-list [data-ticket]").forEach((b) => b.classList.toggle("active", b.dataset.ticket === id));
  const nextBox = $(".pn-messages");
  if (nextBox) {
    const switched = prevId !== t.id;
    const hasNew = t.messages.length > prevCount;
    nextBox.scrollTop = (switched || (wasNearBottom && hasNew) || wasNearBottom) ? nextBox.scrollHeight : prevTop;
  }
  if (scroll) $("#pn-inbox-detail").scrollIntoView({ block: "nearest" });
}

// ---------- Bilgi Bankası: yayımlamadan önce dene ----------
async function runPreview(ev) {
  ev.preventDefault();
  const out = $("#pn-preview-out");
  out.textContent = "Aranıyor…";
  try {
    const r = await hnApi("/api/knowledge/preview", { method: "POST", json: { question: $("#pn-preview-q").value, draftText: $("#pn-preview-draft").value } });
    out.innerHTML = `
      <p><strong>Asistanın cevabı (${r.source === "draft" ? "taslak" : "yayımlanmış belge"}):</strong> ${esc(r.answer)}</p>
      <p class="small muted">Cevaplanabilirlik olasılığı ${pct(r.probability)} · eşik ${pct(r.threshold)} · ${r.embedding ? "hibrit arama" : "yalnızca BM25"} · ${esc(r.reason)}</p>
      <table class="table small"><thead><tr><th>#</th><th>Aday cümle</th><th>BM25</th><th>Kosinüs</th><th>Skor</th></tr></thead><tbody>
      ${r.candidates.map((c) => `<tr><td>${c.rank}</td><td>${esc(c.text)}</td><td>${c.bm25.toFixed(2)}</td><td>${c.cosine.toFixed(3)}</td><td>${c.score.toFixed(3)}</td></tr>`).join("")}</tbody></table>`;
  } catch (e) { out.textContent = e.message; }
}

// ---------- Entegrasyonlar: kurulum sihirbazı ----------
const setupTr = { connect: "Mağazayı bağla", knowledge: "Bilgi ekle", test: "Widget'ı test et", publish: "Yayımla" };
async function loadSetup(start = false) {
  const s = await hnApi(start ? "/api/setup/start" : "/api/setup", start ? { method: "POST" } : {});
  $("#pn-setup").innerHTML = s.steps.map((st) => `<li class="${st.done ? "done" : st.step === s.next ? "current" : ""}">
    <strong>${esc(setupTr[st.step])}</strong> ${st.done ? `<span class="muted small">tamamlandı · ${esc(shortDate(st.completedAt))}</span>`
      : st.step === s.next ? `<button class="btn btn-sm btn-primary" data-setup="${st.step}" type="button">Tamamlandı olarak işaretle</button>` : ""}
    ${st.step === "knowledge" ? (s.hints.knowledgeChunks > 0 ? `<span class="muted small"> (${s.hints.knowledgeChunks} belge parçası)</span>`
      : ` <span class="nav-step">Gerekli</span> <a href="#" class="small" data-go="policies">Bilgi Bankası'nda PDF yükle</a>`) : ""}</li>`).join("");
  $("#pn-setup-time").textContent = s.setupMinutes != null ? `Kurulum süresi: ${s.setupMinutes} dk` : s.startedAt ? "Kurulum sürüyor" : "";
}

// ---------- Müşteri işlemleri (Prompt 10): işlem seviyesi, bağlantı anahtarı, denetim kaydı ----------
const levelTr = { catalog_only: "Yalnızca katalog (pilot)", order_read: "Sipariş durumunu okuyabilir", return_request: "Temsilci onaylı iade talebi açabilir" };
const resultTr = { ok: "başarılı", denied: "reddedildi", not_found: "bulunamadı", error: "hata", duplicate: "yinelenen", need_order: "numara istendi" };
async function loadWoo() {
  const [l, a] = await Promise.all([hnApi("/api/integrations/woocommerce/customer-link"), hnApi("/api/audit-log?limit=30")]);
  // WordPress eklentisi widget anahtarını bağlanırken kendisi alır ve SSS'yi kendi "Asistanı eğit" ekranında yönetir;
  // bu yüzden WooCommerce bağlıyken bu iki kart gizlenir (anahtarı "Yenile" ile değiştirmek bağlantıyı bozardı).
  $("#pn-widget-faq")?.classList.toggle("hidden", l.connectorType === "woocommerce");
  $("#pn-woo").innerHTML = `
    <form id="pn-level-form" class="row small"><label>İşlem seviyesi
      <select id="pn-level">${l.levels.map((v) => `<option value="${v}" ${v === l.actionLevel ? "selected" : ""}>${esc(levelTr[v] || v)}</option>`).join("")}</select></label>
      <button class="btn btn-sm" type="submit">Kaydet</button></form>
    ${l.connectorType === "woocommerce" ? `<p class="small muted mt-1">Açık araçlar: ${l.allowedTools.map((x) => `<code>${esc(x)}</code>`).join(" ")}</p>` : ""}
    <p class="small">${l.connectorType === "woocommerce" ? "" : "<strong>Not:</strong> müşteri araçları yalnızca WooCommerce bağlantısında çalışır. "}Müşteri bağlantı anahtarı: ${l.configured ? `kayıtlı (${esc(shortDate(l.createdAt))})` : "yok"}
      <button id="pn-woo-rotate" class="btn btn-sm" type="button">${l.configured ? "Yeniden üret" : "Üret"}</button></p>
    <div id="pn-woo-secret"></div>
    <details><summary class="small">Denetim kaydı (son 30)</summary><table class="table small"><thead><tr><th>Zaman</th><th>Kim</th><th>Araç</th><th>Kaynak</th><th>Sonuç</th></tr></thead><tbody>
    ${a.entries.map((e) => `<tr><td>${esc(shortDate(e.createdAt))}</td><td>${esc(e.actorType)} ${esc(e.actorId)}</td><td>${esc(e.tool)}</td><td>${esc(e.resource)}</td><td>${esc(resultTr[e.result] || e.result)}${e.detail ? ` · ${esc(e.detail)}` : ""}</td></tr>`).join("") || `<tr><td colspan="5" class="muted">Kayıt yok.</td></tr>`}</tbody></table></details>
    ${a.returnRequests.length ? `<p class="small"><strong>Onay bekleyen iade talepleri:</strong> ${a.returnRequests.filter((r) => r.status === "temsilci_onayi_bekliyor").map((r) => `#${r.orderId}`).join(", ") || "yok"}</p>` : ""}`;
}

// ---------- Ekip ----------
async function loadTeam() {
  const t = await hnApi("/api/team");
  $("#pn-team").innerHTML = `<table class="table small"><thead><tr><th>Ad</th><th>Kullanıcı adı</th><th>Rol</th></tr></thead><tbody>${t.members.map((m) =>
    `<tr><td>${esc(m.name || "")}</td><td>${esc(m.username || "—")}</td><td>${esc(m.role === "owner" ? "Sahip" : m.role)}</td></tr>`).join("")}</tbody></table><p class="small muted">${esc(t.note)}</p>`;
}

// ---------- Raporlar ----------
async function loadReports() {
  const from = $("#pn-rep-from").value, to = $("#pn-rep-to").value;
  const r = await hnApi(`/api/reports?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`);
  if (!from) $("#pn-rep-from").value = r.from;
  const kpi = (label, value) => `<div class="card stat"><span class="muted small">${label}</span><strong>${value}</strong></div>`;
  $("#pn-rep-kpis").innerHTML = r.empty ? `<p class="muted">Bu tarih aralığında görüşme yok.</p>` :
    kpi("Görüşme", r.conversations) + kpi("Asistanın kendi çözdüğü", pct(r.aiOnlyRate)) + kpi("Temsilciye aktarım", pct(r.handoffRate)) +
    kpi("\"Çözüldü\" oranı", pct(r.resolvedRate)) + kpi("Medyan ilk yanıt", r.medianFirstReplySeconds == null ? "—" : `${r.medianFirstReplySeconds} sn`) +
    kpi("Puan ortalaması", r.averageRating == null ? "—" : `${r.averageRating} (${r.ratingCount})`);
  $("#pn-rep-reasons").innerHTML = r.handoffReasons.length ? `<table class="table small"><tbody>${r.handoffReasons.map((x) => `<tr><td>${esc(x.reason)}</td><td>${x.count}</td></tr>`).join("")}</tbody></table>` : `<p class="muted">Aktarım yok.</p>`;
  try {
    const m = await hnApi("/api/reports/handoff-risk");
    $("#pn-rep-risk").innerHTML = `<p class="small">Test AUC: model <strong>${m.auc_model_test.toFixed(3)}</strong>, kural (anahtar kelime) ${m.auc_rule_test.toFixed(3)}.</p><p class="small muted">Veri: ${esc(m.data)}. Gerçek görüşmeler biriktikçe yeniden eğitilmelidir (ml/handoff_risk/train.py).</p>`;
  } catch { $("#pn-rep-risk").innerHTML = `<p class="muted">Model yok.</p>`; }
  const c = await hnApi("/api/reports/clusters");
  $("#pn-rep-clusters").innerHTML = !c.available || !c.clusters.length ? `<p class="muted">${esc(c.reason || "Küme yok.")}</p>` :
    `<p class="small muted">${c.items} soru, k = ${c.k} (siluet ${c.silhouette})</p>` + c.clusters.map((k, i) => `
      <div class="card-sub mb-2"><div class="row-between"><strong>${esc(k.title)}</strong><span class="small muted">${k.size} soru · son 7 gün ${k.last7Days}, önceki 7 gün ${k.previous7Days}</span></div>
      <ul class="small">${k.examples.map((e) => `<li>${esc(e)}</li>`).join("")}</ul>
      <form class="row" data-faq-cluster="${i}"><input class="input" name="answer" placeholder="Bu soruya mağazanın cevabı" required /><button class="btn btn-sm" type="submit">SSS ekle</button></form></div>`).join("");
  pn.clusters = c.clusters || [];
}

// ---------- Modeller ----------
// İç içe ölçüm (ör. cevaplanabilirlikte full/bm25) "[object Object]" yerine ilk sayısal alanlarıyla gösterilir.
function metricText(v) {
  if (typeof v === "number") return v.toFixed(3);
  if (v && typeof v === "object") {
    const nums = Object.entries(v).filter(([, x]) => typeof x === "number").slice(0, 2);
    return nums.length ? `(${nums.map(([k, x]) => `${k} ${x.toFixed(3)}`).join(", ")})` : "—";
  }
  return v;
}

async function loadModels() {
  const m = await hnApi("/api/models");
  $("#pn-models-registry").innerHTML = `<table class="table small"><thead><tr><th>Model</th><th>Sürüm</th><th>Durum</th><th>Doğrulama</th><th>Kalibrasyon</th><th>Ölçüm</th></tr></thead><tbody>${m.registry.map((r) => `
    <tr><td>${esc(r.name)}<div class="muted">${esc(r.task)}</div></td><td>${esc(r.version)}</td><td>${esc(r.status)}</td>
    <td>${r.verified ? "özet doğrulandı" : `<strong>${esc(r.verification)}</strong>`}</td>
    <td>${r.calibration ? esc(`T=${r.calibration.temperature ?? "—"}${r.calibration.ece_before != null ? `, ECE ${(+r.calibration.ece_before).toFixed(3)} → ${(+r.calibration.ece_after).toFixed(3)}` : ""}`) : "—"}</td>
    <td class="muted">${esc(r.metrics ? Object.entries(r.metrics).slice(0, 3).map(([k, v]) => `${k}: ${metricText(v)}`).join("; ") : "—")}</td></tr>`).join("")}</tbody></table>`;
  $("#pn-models-eval").textContent = m.latestEval || "Değerlendirme raporu yok.";
  try {
    const d = await hnApi("/api/ml/drift");
    const levelTr = { kararli: "kararlı", izlenmeli: "izlenmeli", kayma: "KAYMA", yetersiz_veri: "yetersiz veri" };
    const signalTr = { niyet_guveni: "Niyet modeli güveni", gorsel_iade_guveni: "Görsel iade modeli güveni" };
    $("#pn-models-drift").innerHTML = (d.alert ? `<p class="small" style="color:#b91c1c"><strong>Uyarı:</strong> en az bir modelde güven dağılımı belirgin biçimde değişti. Örnek görüşmeleri inceleyin; gerekiyorsa modeli yeniden eğitin.</p>` : "") +
      `<table class="table small"><thead><tr><th>Sinyal</th><th>PSI</th><th>Durum</th><th>Örnek (önceki / son)</th></tr></thead><tbody>${d.results.map((r) =>
        `<tr><td>${esc(signalTr[r.signal] || r.signal)}</td><td>${r.psi == null ? "—" : r.psi.toFixed(3)}</td><td>${esc(levelTr[r.level] || r.level)}</td><td>${r.referenceCount} / ${r.currentCount}</td></tr>`).join("")}</tbody></table>
      <p class="small muted">Eşikler: ${d.thresholds.watch} izlenmeli, ${d.thresholds.alert} kayma; her pencerede en az ${d.thresholds.minSamples} örnek gerekir. ${esc(d.note)}</p>`;
  } catch (e) { $("#pn-models-drift").innerHTML = `<p class="muted">${esc(e.message)}</p>`; }
  $("#pn-models-exp").textContent = m.experiment || "Deney raporu yok.";
  try {
    const [shadow, thr] = await Promise.all([hnApi("/api/ml/vision/shadow"), hnApi("/api/ml/vision/threshold-suggestion?costRatio=5")]);
    $("#pn-models-vision").innerHTML = `
      <p class="small"><strong>Gölge model:</strong> ${shadow.shadowModel ? `${esc(shadow.shadowModel.version)} · ${shadow.predictions} tahmin · uyum ${pct(shadow.agreement)} · temsilciye göre doğruluk: etkin ${pct(shadow.activeAccuracyVsAgent)}, aday ${pct(shadow.shadowAccuracyVsAgent)}` : "kayıtlı aday yok"}</p>
      <p class="small"><strong>Eşik önerisi</strong> (1 hatalı onay = 5 hatalı ret): ${thr.available ? `%${(thr.threshold * 100).toFixed(0)} (şu an %${(thr.currentThreshold * 100).toFixed(0)}); hatalı onay ${thr.currentFalseApprovals} → ${thr.falseApprovals}, hatalı ret ${thr.currentFalseRejections} → ${thr.falseRejections}. Öneri otomatik uygulanmaz.` : esc(thr.reason)}</p>`;
  } catch (e) { $("#pn-models-vision").innerHTML = `<p class="muted">${esc(e.message)}</p>`; }
}

// ---------- Olaylar ----------
// app.js switchView her görünüm değişiminde çağırır (ilk açılış dahil).
function panelOnView(v) {
  clearInterval(pn.timer);
  if (v === "inbox") {
    loadInbox().catch((e) => toast(e.message, true));
    // Yeni mesajlar için yoklama; temsilci yazarken yeniden çizilmez.
    // Canlı bağlantı (app.js hnLive) varken yoklama 30 sn'de bir yedektir; yoksa 4 sn.
    pn.lastPoll = Date.now();
    pn.timer = setInterval(() => {
      if (typeof hnLive !== "undefined" && hnLive.ok && Date.now() - pn.lastPoll < 30000) return;
      pn.lastPoll = Date.now();
      if (!document.activeElement?.closest("#pn-reply-form")) loadInbox().catch(() => {});
    }, 4000);
  }
  if (v === "reports") loadReports().catch((e) => toast(e.message, true));
  if (v === "lab") loadModels().catch((e) => toast(e.message, true));
  if (v === "widget") { loadSetup(true).catch(() => {}); loadWoo().catch(() => {}); }
  if (v === "face") loadTeam().catch(() => {});
}

document.addEventListener("click", async (ev) => {
  const t = ev.target;
  const f = t.closest("#pn-inbox-filters [data-status]");
  if (f) { pn.status = f.dataset.status; loadInbox().catch((e) => toast(e.message, true)); }
  const item = t.closest("#pn-inbox-list [data-ticket]");
  if (item) loadTicket(item.dataset.ticket).catch((e) => toast(e.message, true));
  if (t.id === "pn-claim") { await hnApi(`/api/inbox/${encodeURIComponent(pn.selected)}/claim`, { method: "POST" }).then(() => loadInbox()).catch((e) => toast(e.message, true)); }
  if (t.id === "pn-close" && confirm("Görüşme kapatılsın mı?")) { await hnApi(`/api/tickets/${encodeURIComponent(pn.selected)}/close`, { method: "POST" }).then(() => loadInbox()).catch((e) => toast(e.message, true)); }
  const step = t.closest("[data-setup]");
  if (step) { await hnApi(`/api/setup/${step.dataset.setup}`, { method: "POST" }).then(() => loadSetup()).catch((e) => toast(e.message, true)); }
  if (t.id === "pn-rep-apply") loadReports().catch((e) => toast(e.message, true));
  if (t.id === "pn-woo-rotate" && confirm("Yeni anahtar üretilsin mi? Eklentideki eski anahtar geçersiz olur.")) {
    try {
      const s = await hnApi("/api/integrations/woocommerce/customer-link", { method: "POST" });
      await loadWoo();
      $("#pn-woo-secret").innerHTML = `<div class="card-sub small"><p>${esc(s.detail)}</p><p>Eklenti ayarına (Müşteri bağlantı anahtarı): <code>${esc(s.linkSecret)}</code></p><p>WooCommerce → Ayarlar → Gelişmiş → Webhook gizli anahtarı: <code>${esc(s.webhookSecret)}</code></p></div>`;
    } catch (e) { toast(e.message, true); }
  }
});
document.addEventListener("submit", async (ev) => {
  const form = ev.target;
  if (form.id === "pn-preview-form") return runPreview(ev);
  if (form.id === "pn-level-form") {
    ev.preventDefault();
    try { await hnApi("/api/integrations/action-level", { method: "PUT", json: { level: $("#pn-level").value } }); toast($("#pn-level").value === "return_request" ? "İşlem seviyesi kaydedildi. Mağaza katalog seviyesinde bağlandıysa WooCommerce anahtarı salt okunurdur: WordPress → HelpNest → Kurulum ekranından bağlantıyı kesip yeniden bağlanın." : "İşlem seviyesi kaydedildi."); await loadWoo(); }
    catch (e) { toast(e.message, true); }
  }
  if (form.id === "pn-reply-form") {
    ev.preventDefault();
    const message = $("#pn-reply-text").value.trim(); if (!message) return;
    try { await hnApi(`/api/tickets/${encodeURIComponent(pn.selected)}/reply`, { method: "POST", json: { message } }); $("#pn-reply-text").value = ""; await loadInbox(); toast("Yanıt gönderildi."); }
    catch (e) { toast(e.message, true); }
  }
  if (form.id === "pn-label-form") {
    ev.preventDefault();
    try { await hnApi(`/api/tickets/${encodeURIComponent(pn.selected)}/intent-feedback`, { method: "POST", json: { intent: $("#pn-label").value } }); toast("Etiket kaydedildi; kişisel veriler maskelendi."); await loadTicket(pn.selected, false); }
    catch (e) { toast(e.message, true); }
  }
  if (form.dataset.faqCluster != null) {
    ev.preventDefault();
    const cluster = pn.clusters[+form.dataset.faqCluster];
    try { await hnApi("/api/faqs", { method: "POST", json: { question: cluster.title, answer: form.answer.value } }); toast("SSS eklendi; Bilgi Bankası güncellendi."); form.reset(); }
    catch (e) { toast(e.message, true); }
  }
});
$("#pn-inbox-search")?.addEventListener("input", (ev) => { pn.q = ev.target.value; clearTimeout(pn.searchT); pn.searchT = setTimeout(() => loadInbox().catch(() => {}), 300); });

// Görüşme değişti (SSE): gelen kutusu açıksa hemen yenilenir; temsilci yazarken metni, odağı ve imleci korunur (loadTicket).
document.addEventListener("hn:ticket-changed", () => {
  if (hnState.view !== "inbox") return;
  pn.lastPoll = Date.now();
  loadInbox().catch(() => {});
});
