const $ = (selector) => document.querySelector(selector);
const state = { token: "", data: {}, tab: "overview", selectedTicket: "", replyDrafts: {}, photoUrls: [] };
const titles = { overview: "Genel bakış", tickets: "Müşteri görüşmeleri", orders: "Sipariş kayıtları", returns: "İade işlemleri", integration: "Widget entegrasyonu" };
const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
const tl = (value) => Number(value || 0).toLocaleString("tr-TR", { style: "currency", currency: "TRY" });
const when = (value) => esc(value || "—");
const orderStatus = (value) => ({ HAZIRLANIYOR: "Hazırlanıyor", HAZIR: "Hazırlandı", KARGODA: "Kargoda", TESLIM_EDILDI: "Teslim edildi", IPTAL: "İptal edildi" })[value] || value;
const orderWhen = (value) => {
  if (!value) return "—";
  const date = new Date(String(value).replace(" ", "T") + "Z");
  return Number.isNaN(date.getTime()) ? esc(value) : esc(new Intl.DateTimeFormat("tr-TR", { timeZone: "Europe/Istanbul", dateStyle: "short", timeStyle: "medium" }).format(date));
};
function note(message, error = false) { const el = $("#notice"); el.textContent = message; el.className = error ? "error" : ""; }

async function api(path, options = {}) {
  const headers = { ...(options.headers || {}) };
  if (state.token) headers.Authorization = `Bearer ${state.token}`;
  if (options.json !== undefined) { headers["Content-Type"] = "application/json"; options.body = JSON.stringify(options.json); }
  const response = await fetch(path, { ...options, headers });
  const data = response.headers.get("content-type")?.includes("application/json") ? await response.json() : await response.text();
  if (!response.ok) {
    if (response.status === 401) state.token = "";
    throw new Error(data?.detail || `İstek başarısız (${response.status}).`);
  }
  return data;
}
async function enter() {
  const account = await api("/api/merchant/demo-session", { method: "POST", json: {} });
  state.token = account.token;
  $("#store-name").textContent = account.store.storeName;
  await load();
}
async function load() {
  const [dashboard, orders, returns, connection, widget] = await Promise.all([
    api("/api/dashboard"), api("/api/merchant/orders"), api("/api/commerce/returns"),
    api("/api/store/connection"), api("/magaza/widget-durum")
  ]);
  state.data = { dashboard, orders, returns, connection, widget };
  $("#queue-count").textContent = dashboard.stats.activeQueue || "";
  render();
}
function select(tab) {
  state.tab = tab;
  document.querySelectorAll("[data-tab]").forEach((button) => button.classList.toggle("active", button.dataset.tab === tab));
  document.querySelectorAll(".view").forEach((view) => view.classList.toggle("hidden", view.id !== tab));
  $("#page-title").textContent = titles[tab];
  render();
}
function render() {
  if (!state.data.dashboard) return;
  const { dashboard, orders, returns, connection, widget } = state.data;
  if (state.tab === "overview") {
    $("#overview").innerHTML = `<div class="stats">
      <div class="card stat">Temsilci kuyruğu<strong>${dashboard.stats.activeQueue}</strong></div>
      <div class="card stat">Toplam görüşme<strong>${dashboard.stats.totalTickets}</strong></div>
      <div class="card stat">Sipariş<strong>${orders.length}</strong></div>
      <div class="card stat">Bekleyen iade<strong>${returns.filter((r) => r.karar === "INCELEMEDE").length}</strong></div>
    </div><div class="card section"><h2>Son işlemler</h2><div class="stack">${orders.slice(0, 5).map((o) => `<div class="row"><span>Sipariş #${o.id} · ${esc(o.musteri)}</span><span>${orderWhen(o.tarih)} · ${tl(o.toplam)}</span></div>`).join("") || "Henüz sipariş yok."}</div></div>`;
  }
  if (state.tab === "tickets") renderTickets();
  if (state.tab === "orders") {
    $("#orders").innerHTML = orders.length ? orders.map((o) => `<article class="card order">
      <div class="row"><strong>Sipariş #${o.id} · ${esc(o.musteri)}</strong><span class="pill">${esc(orderStatus(o.durum))}</span></div>
      <div class="small muted">${orderWhen(o.tarih)} · ${esc(o.email)} · Müşteri #${o.kullanici_id}</div>
      <ul class="items">${o.kalemler.map((k) => `<li>${esc(k.urun_ad)} × ${k.adet} · ${tl(k.birim_fiyat * k.adet)}${k.iade_durumu ? ` · İade: ${esc(k.iade_durumu)}` : ""}</li>`).join("")}</ul>
      <div class="small">Teslimat: ${esc(o.adres || "Belirtilmedi")}</div>
      ${o.hazir_tarihi ? `<div class="small muted">Hazırlandı: ${orderWhen(o.hazir_tarihi)}</div>` : ""}
      ${o.teslim_tarihi ? `<div class="small muted">Teslim edildi: ${orderWhen(o.teslim_tarihi)}</div>` : ""}
      <div class="row"><span>Ödeme kaydı: ${tl(-Number(o.odeme_kurus) / 100)} · Kargo: ${tl(Number(o.kargo_kurus) / 100)}</span><strong>Toplam: ${tl(o.toplam)}</strong></div>
      ${o.durum === "HAZIR" ? `<div class="actions"><button class="primary" data-deliver="${o.id}" type="button">Teslimatı onayla</button></div>` : ""}
    </article>`).join("") : `<div class="card section">Henüz sipariş yok.</div>`;
  }
  if (state.tab === "returns") renderReturns();
  if (state.tab === "integration") {
    const active = widget.connected && Number(widget.config?.storeId) === Number(dashboard.store.id);
    $("#integration").innerHTML = `<div class="card section stack"><h2>Yerel mağaza bağlantısı</h2>
      <p>Bu mağazanın vitrini HelpNest widget'ını bu bağlantı üzerinden kullanır.</p>
      <div>Durum: <span class="pill ${active ? "" : "pending"}">${active ? "Bağlı" : "Bağlı değil"}</span></div>
      <label>Widget anahtarı<div class="code">${esc(dashboard.store.widgetKey)}</div></label>
      <form id="connection-form" class="stack">
        <label>Mağaza platformu<select id="connector-type"><option value="manav_local" ${connection.connectorType === "manav_local" ? "selected" : ""}>Yerel Manavınız</option><option value="woocommerce" ${connection.connectorType === "woocommerce" ? "selected" : ""}>WooCommerce</option></select></label>
        <label>WooCommerce site adresi<input id="connector-url" type="url" value="${esc(connection.apiBaseUrl || "")}" placeholder="https://magazam.example" /></label>
        <label>REST anahtarı ortam değişkeni adı<input id="connector-credential" value="${esc(connection.credentialRef || "")}" placeholder="HELPNEST_WOO_CREDENTIALS" /></label>
        <p class="small muted">WooCommerce bağlantısı şu anda yalnızca ürün arama, fiyat ve stok okur. REST anahtarının kendisini bu forma yazmayın.</p>
        <div class="actions"><button class="primary" type="submit">Bağlantıyı kaydet</button></div>
      </form>
      <div>Bağlantı durumu: <strong>${esc(connection.status)}</strong>${connection.lastError ? ` · ${esc(connection.lastError)}` : ""}</div>
      <div class="actions"><button id="bind-local" class="primary">Yerel vitrini bağla</button><button id="test-connection">Bağlantıyı test et</button></div>
      <p class="small muted">WooCommerce eklentisi ayrı olarak korunur. Sunucu API kimlik bilgilerini widget anahtarına yazmayın.</p>
    </div>`;
  }
}
function renderTickets() {
  const currentDraft = $("#reply-text");
  if (currentDraft?.dataset.replyTicket) state.replyDrafts[currentDraft.dataset.replyTicket] = currentDraft.value;
  const tickets = state.data.dashboard.tickets;
  if (!tickets.some((t) => t.id === state.selectedTicket)) state.selectedTicket = tickets[0]?.id || "";
  const active = tickets.find((t) => t.id === state.selectedTicket);
  $("#tickets").innerHTML = `<div class="two-col"><div class="card section"><h2>Görüşmeler</h2><div class="ticket-list">${tickets.map((t) => `<button data-ticket="${esc(t.id)}" class="${t.id === state.selectedTicket ? "active" : ""}"><strong>${esc(t.customerName)}</strong><span class="small">${esc(t.state === "AI" ? "NestAI" : t.state)} · ${when(t.updatedAt)}</span><span class="small muted">${esc(t.escalationReason || "")}</span></button>`).join("") || "Henüz görüşme yok."}</div></div>
  <div class="card section">${active ? `<div class="row"><h2>${esc(active.customerName)}</h2><span class="pill ${active.state === "TEMSILCI" ? "pending" : ""}">${esc(active.state === "AI" ? "NestAI" : active.state)}</span></div>
  <p class="small muted">Aktarım: ${esc(active.escalationReason || "Yok")}</p>
  ${active.contextSummary ? `<details><summary>İşlem bağlamı</summary><p class="small">${esc(active.contextSummary)}</p></details>` : ""}
  <div class="messages">${active.messages.map((m) => `<div class="bubble ${m.sender === "Müşteri Temsilcisi" ? "agent" : ""}"><strong>${esc(["HelpNest AI", "Politika Modeli"].includes(m.sender) ? "NestAI" : m.sender)}</strong><div>${esc(m.message)}</div><div class="small muted">${when(m.createdAt)}</div></div>`).join("")}</div>
  ${["AI", "TEMSILCI"].includes(active.state) ? `<form id="reply-form" class="reply-form"><textarea id="reply-text" data-reply-ticket="${esc(active.id)}" placeholder="Müşteriye yanıt yazın" required>${esc(state.replyDrafts[active.id] || "")}</textarea>${active.state === "AI" ? `<p class="small muted">Yanıt gönderdiğinizde görüşmeyi devralırsınız; NestAI bu görüşmede durur.</p>` : ""}<div class="actions"><button class="primary" type="submit">Yanıt gönder</button><button id="close-ticket" type="button">Görüşmeyi kapat</button></div></form>` : `<p class="muted">Bu görüşme kapalı.</p>`}` : "Bir görüşme seçin."}</div></div>`;
}
function renderReturns() {
  state.photoUrls.forEach(URL.revokeObjectURL); state.photoUrls = [];
  const returns = state.data.returns;
  $("#returns").innerHTML = returns.length ? returns.map((r) => `<article class="card return">
    <div class="row"><strong>İade #${r.id} · ${esc(r.musteri)}</strong><span class="pill ${r.karar === "INCELEMEDE" ? "pending" : r.karar === "REDDEDILDI" ? "red" : ""}">${esc(r.karar)}</span></div>
    <div>Sipariş #${r.siparis_id} · ${esc(r.urun_ad)} · ${tl(Number(r.tutar_kurus) / 100)}</div>
    <div class="small muted">Talep: ${when(r.tarih)} · Model: ${esc(r.ai_tahmin)} · Güven: %${Math.round(Number(r.guven) * 100)}</div>
    <div>“${esc(r.musteri_aciklama || "Açıklama yok") }”</div><img data-photo="${r.id}" alt="İade ürün görseli" />
    ${r.karar === "INCELEMEDE" ? `<div class="actions"><button class="primary" data-review="${r.id}" data-decision="ONAYLANDI">Onayla ve ${tl(Number(r.tutar_kurus) / 100)} iade et</button><button class="danger" data-review="${r.id}" data-decision="REDDEDILDI">Reddet</button></div>` : `<div class="small muted">Karar: ${esc(r.aciklama || r.karar)}</div>`}
  </article>`).join("") : `<div class="card section">Henüz iade talebi yok.</div>`;
  document.querySelectorAll("[data-photo]").forEach(async (img) => {
    try {
      const res = await fetch(`/api/commerce/returns/${img.dataset.photo}/photo`, { headers: { Authorization: `Bearer ${state.token}` } });
      if (res.ok) { const url = URL.createObjectURL(await res.blob()); state.photoUrls.push(url); img.src = url; }
    } catch { /* Görsel yoksa karar bilgileri görünür kalır. */ }
  });
}

document.querySelector("nav").addEventListener("click", (event) => { const button = event.target.closest("[data-tab]"); if (button) select(button.dataset.tab); });
$("#panel").addEventListener("click", async (event) => {
  const target = event.target;
  if (target.closest("[data-ticket]")) { state.selectedTicket = target.closest("[data-ticket]").dataset.ticket; renderTickets(); return; }
  if (target.id === "close-ticket") {
    if (!confirm("Bu görüşme kapatılsın mı?")) return;
    try { await api(`/api/tickets/${encodeURIComponent(state.selectedTicket)}/close`, { method: "POST" }); await load(); note("Görüşme kapatıldı."); } catch (error) { note(error.message, true); }
  }
  const delivery = target.closest("[data-deliver]");
  if (delivery) {
    const id = delivery.dataset.deliver;
    if (!confirm(`Sipariş #${id} müşteriye teslim edildi olarak işaretlensin mi?`)) return;
    delivery.disabled = true;
    try { await api(`/api/merchant/orders/${encodeURIComponent(id)}/deliver`, { method: "POST" }); await load(); note(`Sipariş #${id} teslim edildi.`); }
    catch (error) { delivery.disabled = false; note(error.message, true); }
    return;
  }
  const review = target.closest("[data-review]");
  if (review) {
    const item = state.data.returns.find((r) => String(r.id) === review.dataset.review);
    const approve = review.dataset.decision === "ONAYLANDI";
    if (!confirm(approve ? `${item.musteri} için ${tl(Number(item.tutar_kurus) / 100)} bakiyeye iade edilsin mi?` : "Bu iade talebi reddedilsin mi?")) return;
    review.disabled = true;
    try { await api(`/api/commerce/returns/${item.id}/review`, { method: "POST", json: { decision: review.dataset.decision } }); await load(); note(approve ? "İade onaylandı ve bakiye güncellendi." : "İade reddedildi."); }
    catch (error) { review.disabled = false; note(error.message, true); }
  }
  if (target.id === "bind-local") {
    try { await api("/api/store/bind-commerce", { method: "POST" }); await load(); note("Yerel vitrin bağlandı."); } catch (error) { note(error.message, true); }
  }
  if (target.id === "test-connection") {
    try { const result = await api("/api/store/connection/test", { method: "POST" }); await load(); note(result.detail || "Bağlantı testi tamamlandı."); } catch (error) { note(error.message, true); }
  }
});
$("#panel").addEventListener("submit", async (event) => {
  if (event.target.id === "connection-form") {
    event.preventDefault();
    try {
      await api("/api/store/connection", { method: "POST", json: {
        connectorType: $("#connector-type").value,
        apiBaseUrl: $("#connector-url").value,
        credentialRef: $("#connector-credential").value
      } });
      await load(); note("Mağaza bağlantısı kaydedildi.");
    } catch (error) { note(error.message, true); }
    return;
  }
  if (event.target.id !== "reply-form") return;
  event.preventDefault();
  const message = $("#reply-text").value.trim(); if (!message) return;
  try { await api(`/api/tickets/${encodeURIComponent(state.selectedTicket)}/reply`, { method: "POST", json: { message } }); delete state.replyDrafts[state.selectedTicket]; $("#reply-text").value = ""; await load(); note("Yanıt müşteriye gönderildi."); }
  catch (error) { note(error.message, true); }
});
enter().catch((error) => note(error.message, true));
// Temsilci yazarken formu yeniden oluşturmak odağı ve gönderme olayını kaybettirir.
setInterval(() => {
  if (state.token && state.tab !== "integration" && !document.activeElement?.closest("#reply-form"))
    load().catch(() => {});
}, 2500);
