const state = {
  user: null,
  token: localStorage.getItem("manav_token") || "",
  products: [],
  cart: JSON.parse(localStorage.getItem("manav_cart") || "{}"),
  qtyDraft: {},
  walletKurus: 0,
  category: "Hepsi",
  search: "",
  sort: "default",
  view: "store",
  checkoutSig: "",
  checkoutKey: "",
  photoCache: new Map(),
  widgetConnected: false,
  widgetConfig: null,
  supportTicket: sessionStorage.getItem("helpnestStoreTicket") || "",
  supportPollTimer: null,
  faqsCollapsed: false,
  lastMessageCount: 0,
};

const $ = (sel) => document.querySelector(sel);
const $$ = (sel) => Array.from(document.querySelectorAll(sel));
const esc = UI.esc;
const formatTL = UI.tl;
const toast = UI.toast;

/** Stable pastel hue per product so every card has its own calm tint. */
function hueFor(p) {
  const map = { tomato: 4, carrot: 26, cucumber: 110, potato: 38, orange: 32, apple: 355, banana: 50 };
  const known = Object.entries(map).find(([k]) => (p.emoji || "").length && p.sinif_anahtari === k);
  if (known) return known[1];
  const s = String(p.ad || p.urun_ad || "");
  let h = 0;
  for (const ch of s) h = (h * 31 + ch.charCodeAt(0)) % 360;
  return h;
}
const EMOJI_HUE = { "🍅": 4, "🥕": 26, "🥒": 110, "🥔": 38, "🍊": 32, "🍎": 355, "🍌": 50 };
const tint = (p) => EMOJI_HUE[p.emoji] ?? hueFor(p);

async function api(path, options = {}) {
  const headers = { ...(options.headers || {}) };
  if (state.token) headers.Authorization = `Bearer ${state.token}`;
  const isForm = options.body instanceof FormData;
  if (options.json !== undefined) {
    headers["Content-Type"] = "application/json";
    options.body = JSON.stringify(options.json);
  } else if (!isForm && options.body && !headers["Content-Type"]) {
    headers["Content-Type"] = "application/json";
  }
  const res = await fetch(path, { ...options, headers });
  const contentType = res.headers.get("content-type") || "";
  const data = contentType.includes("application/json") ? await res.json() : await res.text();
  if (!res.ok) {
    if (res.status === 401 && state.token && !path.startsWith("/giris")) clearSession();
    throw new Error(typeof data === "object" && data?.detail ? data.detail : "İşlem başarısız.");
  }
  return data;
}

async function loadAuthorizedPhoto(filename, imgEl) {
  if (!filename || !imgEl) return;
  if (state.photoCache.has(filename)) { imgEl.src = state.photoCache.get(filename); return; }
  try {
    const res = await fetch(`/iade-foto/${encodeURIComponent(filename)}`, { headers: { Authorization: `Bearer ${state.token}` } });
    if (!res.ok) return;
    const url = URL.createObjectURL(await res.blob());
    state.photoCache.set(filename, url);
    imgEl.src = url;
  } catch { /* preview is optional */ }
}

/* ================= Session ================= */
function saveSession(sessionData) {
  state.token = sessionData.token;
  state.user = sessionData;
  localStorage.setItem("manav_token", state.token);
  enterApp();
}

function clearSession() {
  state.token = "";
  state.user = null;
  state.supportTicket = "";
  sessionStorage.removeItem("helpnestStoreTicket");
  localStorage.removeItem("manav_token");
  if (state.supportPollTimer) clearInterval(state.supportPollTimer);
  $("#app-shell").classList.add("hidden");
  $("#auth-screen").classList.remove("hidden");
}

function updateUserHeader() {
  const u = state.user;
  if (!u) return;
  $("#user-name").textContent = u.ad;
  $("#user-avatar").textContent = (u.ad || "M").trim().charAt(0).toUpperCase();
}

async function enterApp() {
  $("#auth-screen").classList.add("hidden");
  $("#app-shell").classList.remove("hidden");
  try { state.user = { ...state.user, ...(await api("/me")) }; } catch { /* header falls back to login payload */ }
  updateUserHeader();
  await Promise.all([refreshWallet(), loadProducts(), checkStoreWidgetStatus()]);
  renderCart();
  switchView("store");
}

function switchView(viewName) {
  state.view = viewName;
  $$(".view").forEach((v) => v.classList.add("hidden"));
  $(`#view-${viewName}`).classList.remove("hidden");
  $$(".nav-pill").forEach((btn) => btn.classList.toggle("active", btn.dataset.nav === viewName));
  $("#main-nav").classList.remove("open");
  window.scrollTo({ top: 0, behavior: "smooth" });
  if (viewName === "orders") loadOrders();
  if (viewName === "returns") loadReturnsView();
}

async function refreshWallet() {
  try {
    const data = await api("/cuzdan");
    state.walletKurus = data.kurus || 0;
    $("#wallet-balance").textContent = formatTL(state.walletKurus / 100);
    updateCartSummary();
  } catch { /* ignore */ }
}

/* ================= Catalog & cart ================= */
async function loadProducts() {
  state.products = await api("/urunler");
  renderCategoryChips();
  renderProducts();
}

function renderCategoryChips() {
  const cats = ["Hepsi", ...new Set(state.products.map((p) => p.kategori))];
  $("#category-chips").innerHTML = cats
    .map((c) => `<button class="chip ${state.category === c ? "active" : ""}" data-cat="${esc(c)}" type="button">${esc(c)}</button>`)
    .join("");
}

function renderProducts() {
  const q = state.search.trim().toLocaleLowerCase("tr");
  let list = state.products.filter((p) =>
    (state.category === "Hepsi" || p.kategori === state.category) &&
    (!q || p.ad.toLocaleLowerCase("tr").includes(q) || p.kategori.toLocaleLowerCase("tr").includes(q)));
  if (state.sort === "price-asc") list = [...list].sort((a, b) => a.fiyat - b.fiyat);
  if (state.sort === "price-desc") list = [...list].sort((a, b) => b.fiyat - a.fiyat);
  if (state.sort === "name") list = [...list].sort((a, b) => a.ad.localeCompare(b.ad, "tr"));

  const grid = $("#product-grid");
  if (!list.length) {
    grid.innerHTML = `<div class="empty" style="grid-column:1/-1"><span class="em">🔍</span>Aramanızla eşleşen ürün bulunamadı.</div>`;
    return;
  }
  grid.innerHTML = list.map((p) => {
    const qty = state.qtyDraft[p.id] || 1;
    const inCart = state.cart[p.id] || 0;
    return `
    <article class="product">
      <div class="product-art" style="--h:${tint(p)}"><span>${esc(p.emoji)}</span></div>
      <div class="product-body">
        <div>
          <div class="product-title"><h3>${esc(p.ad)}</h3><span class="price">${formatTL(p.fiyat)} <small>/ kg</small></span></div>
          <div class="row mt-1" style="gap:6px">
            <span class="badge">${esc(p.kategori)}</span>
            ${inCart ? `<span class="badge badge-green">Sepette ${inCart}</span>` : ""}
          </div>
        </div>
        <div class="product-actions">
          <div class="stepper">
            <button type="button" data-qty-dec="${p.id}" aria-label="Azalt">−</button>
            <span>${qty}</span>
            <button type="button" data-qty-inc="${p.id}" aria-label="Arttır">+</button>
          </div>
          <button class="btn btn-primary grow" type="button" data-add-cart="${p.id}">Sepete ekle</button>
        </div>
      </div>
    </article>`;
  }).join("");
}

function saveCart() {
  localStorage.setItem("manav_cart", JSON.stringify(state.cart));
  renderCart();
}

function renderCart() {
  const entries = Object.entries(state.cart).filter(([, qty]) => qty > 0);
  $("#cart-count").textContent = String(entries.reduce((sum, [, qty]) => sum + qty, 0));
  const container = $("#cart-items");
  if (!entries.length) {
    container.innerHTML = `<div class="empty mt-2"><span class="em">🧺</span>Sepetiniz boş.<br/>Mağazadan ürün ekleyin.</div>`;
    updateCartSummary();
    return;
  }
  const map = new Map(state.products.map((p) => [String(p.id), p]));
  container.innerHTML = entries.map(([uid, qty]) => {
    const p = map.get(String(uid));
    if (!p) return "";
    return `
    <div class="cart-line">
      <span class="ic" style="--h:${tint(p)}">${esc(p.emoji)}</span>
      <div>
        <strong>${esc(p.ad)}</strong>
        <div class="row mt-1" style="gap:8px">
          <div class="stepper">
            <button type="button" data-cart-dec="${uid}" aria-label="Azalt">−</button>
            <span>${qty}</span>
            <button type="button" data-cart-inc="${uid}" aria-label="Arttır">+</button>
          </div>
          <button class="btn btn-ghost btn-xs" type="button" data-remove-cart="${uid}">Kaldır</button>
        </div>
      </div>
      <strong class="price">${formatTL(p.fiyat * qty)}</strong>
    </div>`;
  }).join("");
  updateCartSummary();
  if (state.view === "store") renderProducts();
}

function updateCartSummary() {
  const map = new Map(state.products.map((p) => [String(p.id), p]));
  let total = 0;
  for (const [uid, qty] of Object.entries(state.cart)) {
    const p = map.get(String(uid));
    if (p) total += p.fiyat * qty;
  }
  $("#cart-total").textContent = formatTL(total);
  const remaining = state.walletKurus / 100 - total;
  const rem = $("#cart-remaining");
  rem.textContent = formatTL(remaining);
  rem.style.color = remaining < 0 ? "var(--danger)" : "";
  $("#checkout-btn").disabled = total <= 0 || remaining < 0;
}

function openCartDrawer(open) {
  $("#cart-drawer").classList.toggle("open", open);
  $("#cart-drawer").setAttribute("aria-hidden", String(!open));
  $("#cart-backdrop").classList.toggle("hidden", !open);
}

async function submitCheckout() {
  const items = Object.entries(state.cart).filter(([, qty]) => qty > 0).map(([uid, adet]) => ({ urun_id: Number(uid), adet: Number(adet) }));
  if (!items.length) return;
  const sig = JSON.stringify(items);
  if (state.checkoutSig !== sig) {
    state.checkoutSig = sig;
    state.checkoutKey = crypto.randomUUID ? crypto.randomUUID() : String(Date.now());
  }
  const btn = $("#checkout-btn");
  btn.disabled = true;
  try {
    const quote = await api("/magaza/widget/tools/quote_order", { method: "POST", json: { kalemler: items } });
    const suggestions = quote.remaining > 0 && quote.suggestions?.length
      ? `<div class="note warn mt-2"><span>🚚</span><span>Ücretsiz kargo için <strong>${formatTL(quote.remaining / 100)}</strong> daha ekleyin. Öneri: ${quote.suggestions.map((s) => `${esc(s.ad)} × ${s.adet}`).join(" veya ")}</span></div>`
      : quote.shipping === 0 ? `<div class="note ok mt-2"><span>🚚</span><span>Kargo ücretsiz.</span></div>` : "";
    const savedAddress = (state.user?.adres || "").trim();
    state.addressDraft = savedAddress;
    const addressHtml = savedAddress
      ? `<div class="note mt-2"><span>📍</span><span><strong>Teslimat:</strong> ${esc(savedAddress)}</span></div>`
      : `<div class="field mt-2"><label for="checkout-address">Teslimat adresi</label><textarea id="checkout-address" rows="2" minlength="10" placeholder="Mahalle, sokak, no, ilçe / il"></textarea><span class="hint">Hesabınıza kaydedilir; sonraki siparişlerde tekrar sorulmaz.</span></div>`;
    const ok = await UI.confirm({
      title: "Siparişi onaylıyor musunuz?",
      bodyHtml: `${addressHtml}
        <dl class="kv mt-2">
          <dt>Ürünler</dt><dd>${formatTL(quote.subtotal / 100)}</dd>
          <dt>Kargo</dt><dd>${quote.shipping ? formatTL(quote.shipping / 100) : "Ücretsiz"}</dd>
          <dt>Toplam</dt><dd style="font-size:1.05rem">${formatTL(quote.total / 100)}</dd>
          <dt>Kalan bakiye</dt><dd>${formatTL(state.walletKurus / 100 - quote.total / 100)}</dd>
        </dl>${suggestions}`,
      confirmText: `${formatTL(quote.total / 100)} öde`,
    });
    if (!ok) return;
    if (!savedAddress) {
      const address = (state.addressDraft || "").trim();
      if (address.length < 10) throw new Error("Teslimat adresi en az 10 karakter olmalıdır.");
      await api("/me/adres", { method: "PUT", json: { address } });
      state.user.adres = address;
    }
    const res = await api("/siparis", {
      method: "POST",
      headers: { "Idempotency-Key": state.checkoutKey },
      json: { kalemler: items, confirmed: true, expectedTotal: quote.total },
    });
    state.cart = {};
    state.checkoutSig = "";
    state.checkoutKey = "";
    saveCart();
    openCartDrawer(false);
    await refreshWallet();
    toast(`Sipariş #${res.siparis_id} oluşturuldu.`);
  } catch (err) {
    toast(err.message, true);
  } finally {
    updateCartSummary();
  }
}

/* ================= Orders & returns ================= */
function statusBadge(status) {
  const map = {
    ONAYLANDI: ["badge-green", "Onaylandı"],
    INCELEMEDE: ["badge-amber", "İncelemede"],
    REDDEDILDI: ["badge-red", "Reddedildi"],
    VAZGECILDI: ["", "Vazgeçildi"],
    HAZIRLANIYOR: ["badge-blue", "Hazırlanıyor"],
    KARGODA: ["badge-violet", "Kargoda"],
    IPTAL: ["badge-red", "İptal edildi"],
  };
  const [cls, label] = map[status] || ["", status];
  return `<span class="badge ${cls}">${esc(label)}</span>`;
}

function shortDate(s) {
  if (!s) return "";
  const d = new Date(String(s).replace(" ", "T") + (String(s).includes("Z") ? "" : "Z"));
  return isNaN(d) ? s : d.toLocaleString("tr-TR", { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" });
}

async function loadOrders() {
  const list = $("#orders-list");
  list.innerHTML = `<div class="skeleton" style="height:120px"></div><div class="skeleton" style="height:120px"></div>`;
  try {
    const orders = await api(`/siparisler/${state.user.id}`);
    if (!orders.length) {
      list.innerHTML = `<div class="empty"><span class="em">📦</span>Henüz siparişiniz yok.<button class="btn btn-soft btn-sm mt-1" data-nav-go="store" type="button">Alışverişe başla</button></div>`;
      return;
    }
    list.innerHTML = orders.map((s) => `
      <div class="order">
        <div class="order-head">
          <div class="meta"><strong>Sipariş #${s.id}</strong>${statusBadge(s.durum)}<span class="muted small">${esc(shortDate(s.tarih))}</span></div>
          <strong class="price">${formatTL(s.toplam)}</strong>
        </div>
        <div class="order-lines">
          ${s.kalemler.map((k) => `
            <div class="order-line">
              <span>${esc(k.emoji)} ${esc(k.urun_ad)} <span class="muted">× ${k.adet}</span></span>
              <span class="row" style="gap:8px">${k.iade_durumu ? `<span class="tiny muted">İade</span>${statusBadge(k.iade_durumu)}` : `<span class="muted small">${formatTL(k.birim_fiyat * k.adet)}</span>`}</span>
            </div>`).join("")}
        </div>
        ${s.adres ? `<div class="order-foot"><span>Teslimat: <strong>${esc(s.adres)}</strong></span></div>` : ""}
      </div>`).join("");
  } catch (err) {
    list.innerHTML = `<div class="empty">${esc(err.message)}</div>`;
  }
}

async function loadReturnsView() {
  const [orders, myReturns] = await Promise.all([api(`/siparisler/${state.user.id}`), api(`/iadelerim/${state.user.id}`)]);
  const eligible = [];
  for (const s of orders) for (const k of s.kalemler)
    if (s.durum !== "IPTAL" && (!k.iade_durumu || k.iade_durumu === "VAZGECILDI"))
      eligible.push({ id: k.id, label: `${k.emoji} ${k.urun_ad} × ${k.adet} — Sipariş #${s.id}` });
  const has = eligible.length > 0;
  $("#return-empty-notice").classList.toggle("hidden", has);
  $("#form-return").classList.toggle("hidden", !has);
  const select = $("#return-item-select");
  const prev = select.value;
  select.innerHTML = eligible.map((e) => `<option value="${e.id}">${esc(e.label)}</option>`).join("");
  if (eligible.some((e) => String(e.id) === prev)) select.value = prev;

  const list = $("#my-returns-list");
  if (!myReturns.length) {
    list.innerHTML = `<div class="empty"><span class="em">🧾</span>Henüz iade talebiniz yok.</div>`;
    return;
  }
  list.innerHTML = myReturns.map((r) => {
    const detail = UI.parseJson(r.ml_detail);
    const failed = detail?.checks?.find((c) => !c.passed);
    return `
    <div class="history">
      <img data-photo="${esc(r.foto_adi)}" alt="${esc(r.urun_ad)}" />
      <div class="history-body">
        <div class="row-between"><strong>${esc(r.urun_ad)}</strong>${statusBadge(r.karar)}</div>
        <div class="history-desc">${esc(r.musteri_aciklama || r.aciklama)}</div>
        <div class="tiny muted mt-1">${esc(shortDate(r.tarih))} · Model: ${esc(describeLabel(r.ai_tahmin))} (${UI.pct(r.guven)})</div>
        ${r.karar === "INCELEMEDE" && failed ? `<div class="tiny mt-1" style="color:var(--warn)">İnceleme nedeni: ${esc(failed.title)}</div>` : ""}
      </div>
    </div>`;
  }).join("");
  list.querySelectorAll("img[data-photo]").forEach((img) => loadAuthorizedPhoto(img.dataset.photo, img));
}

const PRODUCE_TR = { apple: "Elma", banana: "Muz", bellpepper: "Dolmalık biber", bittergourd: "Kudret narı", carrot: "Havuç", cucumber: "Salatalık", mango: "Mango", okra: "Bamya", orange: "Portakal", potato: "Patates", strawberry: "Çilek", tomato: "Domates" };
function describeLabel(label) {
  const m = /^(fresh|rotten)(.+)$/.exec(label || "");
  if (!m) return label || "-";
  return `${PRODUCE_TR[m[2]] || m[2]} · ${m[1] === "rotten" ? "bozulmuş" : "sağlam"}`;
}

/** Photo pre-check: quality and visible product only (no spoilage score, so the refund rule cannot be gamed). */
async function precheckReturnPhoto(file) {
  const box = $("#return-precheck");
  box.className = "precheck";
  box.innerHTML = `<div class="note"><span>⏳</span><span>Fotoğraf kontrol ediliyor…</span></div>`;
  try {
    const fd = new FormData();
    fd.append("foto", file);
    fd.append("kalem_id", $("#return-item-select").value);
    const r = await api("/iade/on-analiz", { method: "POST", body: fd });
    const notes = [];
    if (!r.modelOk) notes.push(`<div class="note warn"><span>⚠</span><span>Görsel modeli şu an kullanılamıyor; talebiniz temsilciye iletilecek.</span></div>`);
    if (r.issues?.length) notes.push(`<div class="note warn"><span>💡</span><span><strong>Daha iyi bir fotoğraf deneyin:</strong> ${r.issues.map(esc).join(" ")}</span></div>`);
    if (r.modelOk && !r.match) notes.push(`<div class="note warn"><span>🔎</span><span>Fotoğrafta <strong>${esc(r.visibleProduct)}</strong> görünüyor, seçtiğiniz ürün <strong>${esc(r.expected)}</strong>. Doğru ürünü çektiğinizden emin olun.</span></div>`);
    if (!notes.length) notes.push(`<div class="note ok"><span>✓</span><span>Fotoğraf net ve ürün tanındı${r.visibleProduct ? ` (<strong>${esc(r.visibleProduct)}</strong>)` : ""}.</span></div>`);
    box.innerHTML = `<div class="stack-sm">${notes.join("")}</div>`;
  } catch (err) {
    box.innerHTML = `<div class="note error"><span>✕</span><span>${esc(err.message)}</span></div>`;
  }
}

function renderReturnResult(res) {
  const box = $("#return-result-card");
  box.classList.remove("hidden");
  const ok = res.karar === "ONAYLANDI";
  const a = res.analiz;
  box.innerHTML = `
    <div class="result-head">
      ${UI.ring(res.guven, UI.pct(res.guven), ok ? "var(--accent)" : "var(--warn)")}
      <div class="grow">
        <div class="row wrap" style="gap:8px"><h4>${ok ? "İadeniz onaylandı" : "Temsilci incelemesinde"}</h4>${statusBadge(res.karar)}</div>
        <p class="text-2 small mt-1">${esc(res.aciklama)}</p>
        <p class="tiny muted mt-1">Model sonucu: <strong>${esc(res.tahminTr || describeLabel(res.tahmin))}</strong></p>
      </div>
    </div>
    ${res.kontroller?.length ? `<hr class="divider" /><div class="section-title">Karar nasıl verildi?</div>${UI.checklist(res.kontroller)}` : ""}
    ${a && !a.modelOk ? `<div class="note warn mt-2"><span>⚠</span><span>${esc(a.message)}</span></div>` : ""}`;
  box.scrollIntoView({ behavior: "smooth", block: "nearest" });
}

/* ================= Support widget ================= */
async function checkStoreWidgetStatus() {
  try { applyWidgetConnectionState(await api("/magaza/widget-durum")); }
  catch { applyWidgetConnectionState({ connected: false }); }
}

function applyWidgetConnectionState(res) {
  state.widgetConnected = Boolean(res.connected && res.config);
  state.widgetConfig = res.config || null;
  const root = $("#helpnest-widget-root");
  if (state.widgetConnected) {
    const cfg = state.widgetConfig;
    root.classList.remove("hidden");
    $("#widget-store-title").textContent = `${cfg.storeName} Destek`;
    $("#support-fab-label").textContent = "Yardım";
    renderWidgetFaqs(cfg.faqs || []);
    startWidgetPolling();
  } else {
    root.classList.add("hidden");
    $("#support-popover").classList.add("hidden");
    if (state.supportPollTimer) clearInterval(state.supportPollTimer);
  }
}

function renderWidgetFaqs(faqs) {
  const wrap = $("#widget-faq-chips");
  const box = wrap.closest(".chat-faq");
  box.classList.toggle("hidden", !faqs.length);
  wrap.innerHTML = faqs.map((f) => `<button class="chip" type="button" data-faq-id="${f.id}">${esc(f.question)}</button>`).join("");
}

function startWidgetPolling() {
  if (state.supportPollTimer) clearInterval(state.supportPollTimer);
  state.supportPollTimer = setInterval(() => {
    if (state.widgetConnected && !$("#support-popover").classList.contains("hidden")) syncHelpNestWidget().catch(() => {});
  }, 3500);
}

async function ensureWidgetTicket() {
  if (state.supportTicket) return state.supportTicket;
  const started = await api("/magaza/widget/start", { method: "POST", json: { customerName: state.user?.ad || "Mağaza Müşterisi" } });
  state.supportTicket = started.ticketId;
  sessionStorage.setItem("helpnestStoreTicket", state.supportTicket);
  return state.supportTicket;
}

async function syncHelpNestWidget(extra = {}) {
  if (!state.widgetConnected) return;
  await ensureWidgetTicket();
  const body = () => ({ ticketId: state.supportTicket, customerName: state.user?.ad || "Mağaza Müşterisi", ...extra });
  let data;
  try {
    data = await api("/magaza/widget/chat", { method: "POST", json: body() });
  } catch {
    sessionStorage.removeItem("helpnestStoreTicket");
    state.supportTicket = "";
    await ensureWidgetTicket();
    data = await api("/magaza/widget/chat", { method: "POST", json: body() });
  }

  if (extra.message && data.suggestedTool && typeof showTool === "function") {
    $("#widget-tool").value = data.suggestedTool;
    document.querySelector(".widget-tools").open = true;
    await showTool();
  }

  const msgEl = $("#support-messages");
  const messages = data.messages || [];
  const nearBottom = msgEl.scrollHeight - msgEl.scrollTop - msgEl.clientHeight < 60;
  msgEl.innerHTML = messages.map((m) => {
    const cls = m.sender === "Müşteri" ? "user" : m.sender === "Müşteri Temsilcisi" ? "agent" : m.sender === "Sistem" ? "system" : "bot";
    const who = cls === "user" ? "" : `<span class="who">${esc(m.sender === "HelpNest AI" ? "Asistan" : m.sender)}</span>`;
    return `<div class="msg ${cls}">${who}${esc(m.message)}</div>`;
  }).join("");
  if (nearBottom || messages.length !== state.lastMessageCount) msgEl.scrollTop = msgEl.scrollHeight;
  state.lastMessageCount = messages.length;

  const label = $("#support-state-label");
  if (data.state === "TEMSILCI") { label.innerHTML = `<span class="dot"></span> Müşteri temsilcisi bağlı`; label.style.color = "var(--info)"; }
  else if (data.state === "COZULDU" || data.state === "KAPATILDI") { label.innerHTML = `✓ Görüşme tamamlandı`; label.style.color = "var(--muted)"; }
  else { label.innerHTML = `<span class="dot"></span> Asistan çevrimiçi`; label.style.color = ""; }

  const closed = data.state === "COZULDU" || data.state === "KAPATILDI";
  $("#support-input").disabled = closed;
  $("#support-send-btn").disabled = closed;
  $("#support-input").placeholder = closed ? "Görüşme kapandı — yeni görüşme için ✎" : "Bir soru yazın…";
  $("#support-resolved-btn").classList.toggle("hidden", data.state !== "AI");
  $("#support-rate-select").classList.toggle("hidden", data.state === "AI");
  if (data.rating) $("#support-rate-select").value = String(data.rating);
}

/* ================= Events ================= */
function bindEvents() {
  $$(".auth-tab").forEach((tab) => {
    tab.onclick = () => {
      $$(".auth-tab").forEach((t) => t.classList.remove("active"));
      tab.classList.add("active");
      const mode = tab.dataset.authTab;
      $("#form-login").classList.toggle("hidden", mode !== "login");
      $("#form-register").classList.toggle("hidden", mode !== "register");
    };
  });

  $("#form-login").onsubmit = async (e) => {
    e.preventDefault();
    try { saveSession(await api("/giris", { method: "POST", json: { email: $("#login-email").value, sifre: $("#login-pass").value } })); }
    catch (err) { toast(err.message, true); }
  };

  $("#form-register").onsubmit = async (e) => {
    e.preventDefault();
    try {
      const data = await api("/kayit", { method: "POST", json: { ad: $("#reg-name").value, username: $("#reg-user").value, sifre: $("#reg-pass").value } });
      toast("Hesabınız oluşturuldu. Hoş geldiniz!");
      saveSession(data);
    } catch (err) { toast(err.message, true); }
  };

  $("#mobile-menu-btn").onclick = () => $("#main-nav").classList.toggle("open");
  $$("[data-nav]").forEach((el) => { el.onclick = (e) => { e.preventDefault(); switchView(el.dataset.nav); }; });
  document.addEventListener("click", (e) => { const go = e.target.closest("[data-nav-go]"); if (go) switchView(go.dataset.navGo); });

  $("#logout-btn").onclick = async () => { try { await api("/cikis", { method: "POST" }); } catch {} clearSession(); };

  $("#category-chips").onclick = (e) => {
    const btn = e.target.closest("[data-cat]");
    if (!btn) return;
    state.category = btn.dataset.cat;
    renderCategoryChips();
    renderProducts();
  };
  $("#store-search").oninput = (e) => { state.search = e.target.value; renderProducts(); };
  $("#store-sort").onchange = (e) => { state.sort = e.target.value; renderProducts(); };

  $("#product-grid").onclick = (e) => {
    const inc = e.target.closest("[data-qty-inc]");
    if (inc) { const id = inc.dataset.qtyInc; state.qtyDraft[id] = Math.min(20, (state.qtyDraft[id] || 1) + 1); return renderProducts(); }
    const dec = e.target.closest("[data-qty-dec]");
    if (dec) { const id = dec.dataset.qtyDec; state.qtyDraft[id] = Math.max(1, (state.qtyDraft[id] || 1) - 1); return renderProducts(); }
    const add = e.target.closest("[data-add-cart]");
    if (add) {
      const id = add.dataset.addCart;
      const qty = state.qtyDraft[id] || 1;
      state.cart[id] = (state.cart[id] || 0) + qty;
      state.qtyDraft[id] = 1;
      saveCart();
      const prod = state.products.find((p) => String(p.id) === String(id));
      toast(`${prod ? prod.ad : "Ürün"} × ${qty} sepete eklendi.`);
    }
  };

  $("#cart-open-btn").onclick = () => openCartDrawer(true);
  $("#cart-close-btn").onclick = () => openCartDrawer(false);
  $("#cart-backdrop").onclick = () => openCartDrawer(false);
  document.addEventListener("keydown", (e) => { if (e.key === "Escape") openCartDrawer(false); });
  $("#cart-items").onclick = (e) => {
    const rm = e.target.closest("[data-remove-cart]");
    if (rm) { delete state.cart[rm.dataset.removeCart]; return saveCart(); }
    const inc = e.target.closest("[data-cart-inc]");
    if (inc) { state.cart[inc.dataset.cartInc] = Math.min(50, (state.cart[inc.dataset.cartInc] || 0) + 1); return saveCart(); }
    const dec = e.target.closest("[data-cart-dec]");
    if (dec) { const id = dec.dataset.cartDec; state.cart[id] = (state.cart[id] || 0) - 1; if (state.cart[id] <= 0) delete state.cart[id]; return saveCart(); }
  };
  $("#checkout-btn").onclick = submitCheckout;
  document.addEventListener("input", (e) => { if (e.target.id === "checkout-address") state.addressDraft = e.target.value; });
  $("#refresh-orders-btn").onclick = loadOrders;

  UI.dropzone($("#return-dropzone"), (file) => {
    $("#return-preview-wrap").classList.add("hidden");
    precheckReturnPhoto(file);
  });
  $("#return-item-select").onchange = () => { const f = $("#return-photo-input").files?.[0]; if (f) precheckReturnPhoto(f); };

  $("#form-return").onsubmit = async (e) => {
    e.preventDefault();
    const file = $("#return-photo-input").files?.[0];
    if (!file) return toast("Lütfen ürünün fotoğrafını ekleyin.", true);
    const btn = $("#return-submit-btn");
    btn.disabled = true;
    btn.textContent = "Görüntü modeli inceliyor…";
    try {
      const fd = new FormData();
      fd.append("kalem_id", $("#return-item-select").value);
      fd.append("kullanici_id", String(state.user.id));
      fd.append("foto", file);
      fd.append("aciklama", $("#return-description").value);
      const res = await api("/iade", { method: "POST", body: fd });
      if (res.ticketId) { state.supportTicket = res.ticketId; sessionStorage.setItem("helpnestStoreTicket", res.ticketId); }
      renderReturnResult(res);
      $("#form-return").reset();
      $("#return-preview-img").classList.add("hidden");
      $("#return-preview-wrap").classList.remove("hidden");
      $("#return-precheck").classList.add("hidden");
      await Promise.all([refreshWallet(), loadReturnsView()]);
      toast(res.karar === "ONAYLANDI" ? "İade onaylandı, tutar cüzdanınızda." : "Talebiniz temsilciye iletildi.");
    } catch (err) {
      toast(err.message, true);
    } finally {
      btn.disabled = false;
      btn.textContent = "İade talebini gönder";
    }
  };

  $("#support-fab").onclick = async () => {
    const pop = $("#support-popover");
    pop.classList.toggle("hidden");
    if (!pop.classList.contains("hidden")) {
      await checkStoreWidgetStatus();
      await syncHelpNestWidget();
      $("#support-input").focus();
    }
  };
  $("#support-close-btn").onclick = () => $("#support-popover").classList.add("hidden");
  $("#toggle-faq-list-btn").onclick = () => {
    state.faqsCollapsed = !state.faqsCollapsed;
    $("#widget-faq-chips").classList.toggle("hidden", state.faqsCollapsed);
    $("#toggle-faq-list-btn").textContent = state.faqsCollapsed ? "Göster" : "Gizle";
  };
  $("#widget-faq-chips").onclick = async (e) => {
    const chip = e.target.closest("[data-faq-id]");
    if (chip) await syncHelpNestWidget({ faqId: Number(chip.dataset.faqId) });
  };
  $("#support-new-btn").onclick = async () => {
    sessionStorage.removeItem("helpnestStoreTicket");
    state.supportTicket = "";
    state.lastMessageCount = 0;
    await syncHelpNestWidget();
  };
  $("#support-form").onsubmit = async (e) => {
    e.preventDefault();
    const val = $("#support-input").value.trim();
    if (!val) return;
    $("#support-input").value = "";
    const log = $("#support-messages");
    log.insertAdjacentHTML("beforeend", `<div class="msg user">${esc(val)}</div><div class="msg bot typing"><span class="who">Asistan</span>yazıyor…</div>`);
    log.scrollTop = log.scrollHeight;
    try { await syncHelpNestWidget({ message: val }); }
    catch (err) { toast(err.message, true); log.querySelector(".typing")?.remove(); }
  };
  $("#support-resolved-btn").onclick = () => syncHelpNestWidget({ resolved: true });
  $("#support-rate-select").onchange = (e) => { if (e.target.value) syncHelpNestWidget({ rating: Number(e.target.value) }); };
}

async function bootstrap() {
  bindEvents();
  if (state.token) {
    try {
      state.user = await api("/me");
      await enterApp();
    } catch {
      clearSession();
    }
  }
}

bootstrap();
