const state = {
  user: null,
  token: localStorage.getItem("manav_token") || "",
  products: [],
  cart: {},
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
  ordersLoading: false,
  faqsCollapsed: false,
  lastMessageCount: 0,
};

const $ = (sel) => document.querySelector(sel);
const $$ = (sel) => Array.from(document.querySelectorAll(sel));
const esc = UI.esc;
const formatTL = UI.tl;
const toast = UI.toast;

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

/** Each customer keeps their own cart on a shared computer. */
const cartKey = () => `manav_cart_${state.user?.id || 0}`;
function loadCart() {
  try { state.cart = JSON.parse(localStorage.getItem(cartKey()) || "{}") || {}; } catch { state.cart = {}; }
  localStorage.removeItem("manav_cart");
}

/** Product illustration by model class key; falls back to the emoji if there is no drawing. */
function productImg(p, cls = "") {
  const key = p.sinif_anahtari || "";
  return key
    ? `<img class="${cls}" src="/static/img/${esc(key)}.svg?v=1" alt="${esc(p.ad || p.urun_ad || "")}" loading="lazy" onerror="this.replaceWith(Object.assign(document.createElement('span'),{className:'${cls} img-fallback',textContent:'${esc(p.emoji || "")}'}))" />`
    : `<span class="${cls} img-fallback">${esc(p.emoji || "")}</span>`;
}
const productById = (id) => state.products.find((p) => String(p.id) === String(id));
const productByName = (name) => state.products.find((p) => p.ad === name);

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
  loadCart();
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
  if (viewName === "account") api("/me").then((user) => { state.user = { ...state.user, ...user }; $("#account-address").value = user.adres || ""; }).catch((err) => toast(err.message, true));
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
  if (state.sort === "price-asc") list = [...list].sort((a, b) => a.fiyat_kurus - b.fiyat_kurus);
  if (state.sort === "price-desc") list = [...list].sort((a, b) => b.fiyat_kurus - a.fiyat_kurus);
  if (state.sort === "name") list = [...list].sort((a, b) => a.ad.localeCompare(b.ad, "tr"));

  const grid = $("#product-grid");
  if (!list.length) {
    grid.innerHTML = `<div class="empty" style="grid-column:1/-1">Aramanızla eşleşen ürün yok.</div>`;
    return;
  }
  grid.innerHTML = list.map((p) => {
    const qty = state.qtyDraft[p.id] || 1;
    const inCart = state.cart[p.id] || 0;
    return `
    <article class="product">
      <div class="product-img">${productImg(p)}${inCart ? `<span class="in-cart">Sepette ${inCart} kg</span>` : ""}</div>
      <div class="product-body">
        <div class="product-name">${esc(p.ad)}</div>
        <div class="product-meta">${esc(p.kategori)}</div>
        <div class="price mt-1">${formatTL(p.fiyat_kurus / 100)} <small>/ kg</small></div>
        <div class="product-actions">
          <div class="stepper">
            <button type="button" data-qty-dec="${p.id}" aria-label="Azalt">−</button>
            <span>${qty} kg</span>
            <button type="button" data-qty-inc="${p.id}" aria-label="Arttır">+</button>
          </div>
          <button class="btn btn-primary btn-sm grow" type="button" data-add-cart="${p.id}" aria-label="${esc(p.ad)} sepete ekle">Ekle</button>
        </div>
      </div>
    </article>`;
  }).join("");
}

function saveCart() {
  if (state.user?.id) localStorage.setItem(cartKey(), JSON.stringify(state.cart));
  renderCart();
}

function renderCart() {
  const entries = Object.entries(state.cart).filter(([, qty]) => qty > 0);
  $("#cart-count").textContent = String(entries.reduce((sum, [, qty]) => sum + qty, 0));
  const container = $("#cart-items");
  if (!entries.length) {
    container.innerHTML = `<div class="empty">Sepetiniz boş. Ürün kartlarındaki "Ekle" ile başlayın.</div>`;
    updateCartSummary();
    return;
  }
  const map = new Map(state.products.map((p) => [String(p.id), p]));
  container.innerHTML = entries.map(([uid, qty]) => {
    const p = map.get(String(uid));
    if (!p) return "";
    return `
    <div class="cart-line">
      ${productImg(p, "thumb")}
      <div>
        <div>${esc(p.ad)}</div>
        <div class="row mt-1" style="gap:8px">
          <div class="stepper">
            <button type="button" data-cart-dec="${uid}" aria-label="Azalt">−</button>
            <span>${qty}</span>
            <button type="button" data-cart-inc="${uid}" aria-label="Arttır">+</button>
          </div>
          <button class="btn btn-ghost btn-xs" type="button" data-remove-cart="${uid}">Kaldır</button>
        </div>
      </div>
      <span class="price">${formatTL((p.fiyat_kurus * qty) / 100)}</span>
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
    if (p) total += p.fiyat_kurus * qty; // kuruş
  }
  $("#cart-total").textContent = formatTL(total);
  const remaining = state.walletKurus / 100 - total;
  const rem = $("#cart-remaining");
  rem.textContent = formatTL(remaining);
  rem.style.color = remaining < 0 ? "var(--danger)" : "";
  $("#checkout-btn").disabled = total <= 0 || remaining < 0;
  const hint = $("#cart-hint");
  hint.textContent = remaining < 0 ? `Bakiyeniz yetersiz: ${formatTL(-remaining)} eksik. Sepetten ürün çıkarın.` : "";
  hint.classList.toggle("hidden", remaining >= 0);
  refreshShippingInfo(total);
}

/** Free-shipping progress, from the store's own quote (so the limit always matches the policy). */
let shippingTimer = 0;
function refreshShippingInfo(total) {
  const box = $("#cart-shipping");
  const items = Object.entries(state.cart).filter(([, q]) => q > 0).map(([uid, adet]) => ({ urun_id: Number(uid), adet: Number(adet) }));
  clearTimeout(shippingTimer);
  if (!items.length || !total) { box.classList.add("hidden"); return; }
  shippingTimer = setTimeout(async () => {
    try {
      const q = await api("/magaza/widget/tools/quote_order", { method: "POST", json: { kalemler: items } });
      const limit = (q.subtotal + q.remaining) / 100;
      const pctDone = limit > 0 ? Math.min(100, (q.subtotal / 100 / limit) * 100) : 100;
      box.innerHTML = q.remaining > 0
        ? `<div class="small">Ücretsiz kargoya <strong>${formatTL(q.remaining / 100)}</strong> kaldı</div><div class="meter mt-1"><span style="width:${pctDone}%"></span></div>`
        : `<div class="small ok-text">Kargo ücretsiz</div>`;
      box.classList.remove("hidden");
    } catch { box.classList.add("hidden"); }
  }, 250);
}

// The cart is always visible next to the product list; on small screens "Sepet" scrolls to it.
function openCartDrawer(open) {
  if (!open) return;
  if (state.view !== "store") switchView("store");
  $("#cart-drawer").scrollIntoView({ behavior: "smooth", block: "start" });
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
      ? `<p class="hint mt-2">Ücretsiz kargo için ${formatTL(quote.remaining / 100)} daha ekleyebilirsiniz (örneğin ${quote.suggestions.map((s) => `${esc(s.ad)} × ${s.adet}`).join(" veya ")}).</p>`
      : "";
    const savedAddress = (state.user?.adres || "").trim();
    state.addressDraft = savedAddress;
    const addressHtml = `<div class="field mt-1"><label for="checkout-address">Teslimat adresi</label><textarea id="checkout-address" rows="2" placeholder="Mahalle, sokak, kapı no, ilçe / il">${esc(savedAddress)}</textarea><span class="hint">${savedAddress ? "Gerekirse bu sipariş için değiştirebilirsiniz." : "Hesabınıza kaydedilir; sonraki siparişlerde hazır gelir."}</span></div>`;
    const ok = await UI.confirm({
      title: "Siparişi onayla",
      bodyHtml: `${addressHtml}
        <dl class="kv mt-2">
          <dt>Ürünler</dt><dd>${formatTL(quote.subtotal / 100)}</dd>
          <dt>Kargo</dt><dd>${quote.shipping ? formatTL(quote.shipping / 100) : "Ücretsiz"}</dd>
          <dt><strong>Toplam</strong></dt><dd><strong>${formatTL(quote.total / 100)}</strong></dd>
          <dt>Kalan bakiye</dt><dd>${formatTL(state.walletKurus / 100 - quote.total / 100)}</dd>
        </dl>${suggestions}`,
      confirmText: `Onayla ve öde`,
      validate: (modal) => {
        const field = modal.querySelector("#checkout-address");
        const value = field.value.trim();
        field.setAttribute("aria-invalid", String(value.length < 10));
        if (!value) return "Siparişin gönderilebilmesi için teslimat adresi gerekli.";
        if (value.length < 10) return "Adres çok kısa. Mahalle, sokak, kapı no ve ilçe/il bilgisini yazın.";
        return "";
      },
    });
    if (!ok) return;
    const address = (state.addressDraft || "").trim();
    if (address !== savedAddress) {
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
    toast(`Sipariş #${res.siparis_id} alındı. Siparişlerim sayfasından takip edebilirsiniz.`);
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
    HAZIRLANIYOR: ["", "Hazırlanıyor"],
    HAZIR: ["badge-blue", "Hazırlandı"],
    KARGODA: ["badge-blue", "Kargoda"],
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

async function loadOrders(silent = false) {
  if (state.ordersLoading) return;
  state.ordersLoading = true;
  const list = $("#orders-list");
  if (!silent) list.innerHTML = `<div class="muted">Yükleniyor…</div>`;
  try {
    const orders = await api(`/siparisler/${state.user.id}`);
    if (!orders.length) {
      list.innerHTML = `<div class="empty">Henüz siparişiniz yok. <button class="btn btn-sm" data-nav-go="store" type="button">Ürünlere git</button></div>`;
      return;
    }
    list.innerHTML = orders.map((s) => `
      <div class="order">
        <div class="order-head">
          <div class="meta"><strong>Sipariş #${s.id}</strong><span class="muted small">${esc(shortDate(s.tarih))}</span>${statusBadge(s.durum)}</div>
          <div class="row" style="gap:12px">
            ${s.durum === "HAZIRLANIYOR" ? `<button class="btn btn-ghost btn-xs" type="button" data-cancel-order="${s.id}">Siparişi iptal et</button>` : ""}
            <strong class="price">${formatTL(s.toplam_kurus / 100)}</strong>
          </div>
        </div>
        <div class="order-lines">
          ${s.kalemler.map((k) => `
            <div class="order-line">
              <span class="row" style="gap:10px">${productImg(productByName(k.urun_ad) || { ad: k.urun_ad, emoji: k.emoji }, "thumb-sm")}<span>${esc(k.urun_ad)} <span class="muted">× ${k.adet} kg</span></span></span>
              <span class="row" style="gap:8px">${k.iade_durumu ? `<span class="tiny muted">İade</span>${statusBadge(k.iade_durumu)}` : `<span class="muted small">${formatTL((k.birim_fiyat_kurus * k.adet) / 100)}</span>`}</span>
            </div>`).join("")}
        </div>
        ${s.adres ? `<div class="order-foot"><span>Teslimat: <strong>${esc(s.adres)}</strong></span></div>` : ""}
      </div>`).join("");
  } catch (err) {
    list.innerHTML = `<div class="empty">${esc(err.message)}</div>`;
  } finally { state.ordersLoading = false; }
}

async function loadReturnsView() {
  const [orders, myReturns] = await Promise.all([api(`/siparisler/${state.user.id}`), api(`/iadelerim/${state.user.id}`)]);
  const eligible = [];
  for (const s of orders) for (const k of s.kalemler)
    if (s.durum !== "IPTAL" && (!k.iade_durumu || k.iade_durumu === "VAZGECILDI"))
      eligible.push({ id: k.id, label: `${k.urun_ad} × ${k.adet} kg — Sipariş #${s.id}` });
  const has = eligible.length > 0;
  $("#return-empty-notice").classList.toggle("hidden", has);
  $("#form-return").classList.toggle("hidden", !has);
  const selected = new Set($$(".return-item-check:checked").map((el) => el.value));
  $("#return-items").innerHTML = eligible.map((e) => `<div class="card-sub stack-sm">
    <label class="check"><input class="return-item-check" type="checkbox" value="${e.id}" ${selected.has(String(e.id)) ? "checked" : ""} /><span>${esc(e.label)}</span></label>
    <input class="return-item-photo" type="file" accept="image/jpeg,image/png" data-line="${e.id}" aria-label="${esc(e.label)} fotoğrafı" />
    <div class="return-item-precheck small" data-line="${e.id}"></div>
  </div>`).join("");

  const list = $("#my-returns-list");
  if (!myReturns.length) {
    list.innerHTML = `<div class="empty">Henüz iade talebiniz yok.</div>`;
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
        ${r.karar === "INCELEMEDE" && failed ? `<div class="tiny mt-1">İnceleme nedeni: ${esc(failed.title)}</div>` : ""}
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
async function precheckReturnPhoto(file, lineId) {
  const box = $(`.return-item-precheck[data-line="${lineId}"]`);
  box.className = "precheck";
  box.innerHTML = `<div class="note">Fotoğraf kontrol ediliyor…</div>`;
  try {
    const fd = new FormData();
    fd.append("foto", file);
    fd.append("kalem_id", lineId);
    const r = await api("/iade/on-analiz", { method: "POST", body: fd });
    const notes = [];
    if (!r.modelOk) notes.push(`<div class="note warn">Görsel modeli şu an kullanılamıyor; talebiniz temsilciye iletilecek.</div>`);
    if (r.issues?.length) notes.push(`<div class="note warn"><strong>Daha iyi bir fotoğraf deneyin:</strong> ${r.issues.map(esc).join(" ")}</div>`);
    if (r.modelOk && !r.match) notes.push(`<div class="note warn">Fotoğrafta <strong>${esc(r.visibleProduct)}</strong> görünüyor, seçtiğiniz ürün <strong>${esc(r.expected)}</strong>. Doğru ürünü çektiğinizden emin olun.</div>`);
    if (!notes.length) notes.push(`<div class="note ok">Fotoğraf net ve ürün tanındı${r.visibleProduct ? ` (<strong>${esc(r.visibleProduct)}</strong>)` : ""}.</div>`);
    box.innerHTML = `<div class="stack-sm">${notes.join("")}</div>`;
  } catch (err) {
    box.innerHTML = `<div class="note error">${esc(err.message)}</div>`;
  }
}

function renderReturnResult(res) {
  const box = $("#return-result-card");
  box.classList.remove("hidden");
  const ok = res.karar === "ONAYLANDI";
  const a = res.analiz;
  box.innerHTML = `
    <div class="result-head">
      <div class="grow">
        <div class="row wrap" style="gap:8px"><h4>${ok ? "İadeniz onaylandı" : "Talebiniz temsilciye iletildi"}</h4>${statusBadge(res.karar)}</div>
        <p class="text-2 small mt-1">${esc(res.aciklama)}</p>
        <p class="tiny muted mt-1">Model sonucu: ${esc(res.tahminTr || describeLabel(res.tahmin))} (güven ${UI.pct(res.guven)})</p>
      </div>
    </div>
    ${res.kontroller?.length ? `<div class="section-title mt-2">Kontroller</div>${UI.checklist(res.kontroller)}` : ""}
    ${a && !a.modelOk ? `<div class="note warn mt-2">${esc(a.message)}</div>` : ""}`;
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

  // Sohbet yalnızca gereken alanı açar; işlem listesi müşteriye gösterilmez.
  const conversation = data.conversation || {};
  const needsAddress = (conversation.intent || conversation.Intent) === 'create_order'
    && (conversation.status || conversation.Status) === 'DRAFT'
    && (conversation.missing || conversation.Missing) === 'address';
  const step = data.suggestedTool === 'create_return' ? 'create_return'
    : data.suggestedTool === 'change_address' ? 'change_address'
    : data.suggestedTool === 'order_address' || needsAddress ? 'order_address' : '';
  if (typeof showTool === 'function') {
    if (step) await showTool(step, extra.message || '');
    else if (extra.message) hideTool();
  }
  // Agent aracı bakiyeyi veritabanında düşürür; vitrindeki cüzdanı işlemden sonra tazele.
  const intent = conversation.intent || conversation.Intent;
  const status = conversation.status || conversation.Status;
  if (extra.message && status === 'COMPLETED' && ['create_order', 'cancel_order'].includes(intent))
    await Promise.all([refreshWallet(), loadOrders()]);

  const msgEl = $("#support-messages");
  const messages = data.messages || [];
  const nearBottom = msgEl.scrollHeight - msgEl.scrollTop - msgEl.clientHeight < 60;
  let lastBot = -1;
  messages.forEach((m, i) => { if (m.sender === "NestAI" || m.sender === "HelpNest AI") lastBot = i; });
  const open = data.state === "AI";
  msgEl.innerHTML = messages.map((m, i) => {
    const cls = m.sender === "Müşteri" ? "user" : m.sender === "Müşteri Temsilcisi" ? "agent" : m.sender === "Sistem" ? "system" : "bot";
    const who = cls === "user" ? "" : `<span class="who">${esc(m.sender === "HelpNest AI" ? "NestAI" : m.sender)}</span>`;
    let meta = {};
    try { meta = m.meta ? JSON.parse(m.meta) : {}; } catch { meta = {}; }
    // Where the answer came from: the store's own document or its live data.
    const sources = (meta.sources || []).filter((s) => s.title);
    const src = sources.length
      ? `<div class="msg-source">Kaynak: ${sources.map((s) => (/^https?:\/\//.test(s.url || "") ? `<a href="${esc(s.url)}" target="_blank" rel="noopener noreferrer">${esc(s.title)} →</a>` : esc(s.title)) + (s.page ? `, sayfa ${s.page}` : "")).filter((v, k, a) => a.indexOf(v) === k).join(" · ")}</div>`
      : "";
    // Quick replies only under the newest assistant message, and only while the assistant is answering.
    const quick = open && i === lastBot && i === messages.length - 1 && (meta.suggestions || []).length
      ? `<div class="msg-quick">${meta.suggestions.map((q) => `<button class="chip" type="button" data-quick="${esc(q)}">${esc(q)}</button>`).join("")}</div>`
      : "";
    return `<div class="msg ${cls}">${who}<div class="msg-text">${esc(m.message)}</div>${src}</div>${quick}`;
  }).join("");
  if (nearBottom || messages.length !== state.lastMessageCount) msgEl.scrollTop = msgEl.scrollHeight;
  state.lastMessageCount = messages.length;

  const label = $("#support-state-label");
  if (data.state === "TEMSILCI") { label.textContent = "Müşteri temsilcisi bağlı"; label.style.color = "var(--info)"; }
  else if (data.state === "COZULDU" || data.state === "KAPATILDI") { label.textContent = "Görüşme tamamlandı"; label.style.color = "var(--muted)"; }
  else { label.textContent = "NestAI çevrimiçi"; label.style.color = ""; }

  const closed = data.state === "COZULDU" || data.state === "KAPATILDI";
  $("#support-input").disabled = closed;
  $("#support-send-btn").disabled = closed;
  $("#support-input").placeholder = closed ? "Görüşme kapandı. Yeni görüşme başlatabilirsiniz." : "Sorunuzu yazın";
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
  setInterval(() => { if (state.token && state.view === "orders") loadOrders(true); }, 2000);
  $("#orders-list").addEventListener("click", async (e) => {
    const btn = e.target.closest("[data-cancel-order]");
    if (!btn) return;
    const id = btn.dataset.cancelOrder;
    const ok = await UI.confirm({
      title: `Sipariş #${id} iptal edilsin mi?`,
      bodyHtml: "Sipariş henüz hazırlanıyor. İptal ederseniz ödediğiniz tutar bakiyenize geri yüklenir.",
      confirmText: "İptal et",
      cancelText: "Vazgeç",
      danger: true,
    });
    if (!ok) return;
    btn.disabled = true;
    try {
      const key = crypto.randomUUID ? crypto.randomUUID() : `iptal-${id}-${Date.now()}`;
      const res = await api("/magaza/widget/tools/cancel_order", { method: "POST", headers: { "Idempotency-Key": key }, json: { orderId: Number(id) } });
      toast(res.message || "Sipariş iptal edildi.");
      await Promise.all([refreshWallet(), loadOrders()]);
    } catch (err) {
      toast(err.message, true);
      btn.disabled = false;
    }
  });

  $("#return-items").onchange = (e) => {
    if (!e.target.matches(".return-item-photo")) return;
    const file = e.target.files?.[0];
    if (file) {
      e.target.closest(".card-sub").querySelector(".return-item-check").checked = true;
      precheckReturnPhoto(file, e.target.dataset.line);
    }
  };

  $("#form-return").onsubmit = async (e) => {
    e.preventDefault();
    const selected = $$(".return-item-check:checked");
    if (!selected.length) return toast("En az bir ürün seçin.", true);
    if (selected.some((el) => !el.closest(".card-sub").querySelector(".return-item-photo").files?.[0]))
      return toast("Seçtiğiniz her ürün için ayrı fotoğraf yükleyin.", true);
    const btn = $("#return-submit-btn");
    btn.disabled = true;
    btn.textContent = "Görüntü modeli inceliyor…";
    try {
      const outcomes = [];
      for (const item of selected) {
        const fd = new FormData();
        fd.append("kalem_id", item.value);
        fd.append("kullanici_id", String(state.user.id));
        fd.append("foto", item.closest(".card-sub").querySelector(".return-item-photo").files[0]);
        fd.append("aciklama", $("#return-description").value);
        try {
          const res = await api("/iade", { method: "POST", body: fd });
          outcomes.push(`${item.closest(".card-sub").querySelector("span").textContent}: ${res.aciklama}`);
          if (res.ticketId) { state.supportTicket = res.ticketId; sessionStorage.setItem("helpnestStoreTicket", res.ticketId); }
        } catch (err) { outcomes.push(`${item.closest(".card-sub").querySelector("span").textContent}: ${err.message}`); }
      }
      $("#return-result-card").classList.remove("hidden");
      $("#return-result-card").innerHTML = outcomes.map((entry) => `<p>${esc(entry)}</p>`).join("");
      $("#form-return").reset();
      await Promise.all([refreshWallet(), loadReturnsView()]);
      toast("İade talepleri işlendi.");
    } catch (err) {
      toast(err.message, true);
    } finally {
      btn.disabled = false;
      btn.textContent = "İade talebini gönder";
    }
  };

  $("#form-account-address").onsubmit = async (e) => {
    e.preventDefault();
    try {
      const result = await api("/me/adres", { method: "PUT", json: { address: $("#account-address").value.trim() } });
      state.user.adres = $("#account-address").value.trim();
      toast(result.message || "Teslimat adresi kaydedildi.");
    } catch (err) { toast(err.message, true); }
  };
  $("#form-account-delete").onsubmit = async (e) => {
    e.preventDefault();
    const ok = await UI.confirm({ title: "Hesap silinsin mi?", bodyHtml: "Adınız, e-postanız, adresiniz, görüşmeleriniz ve iade fotoğraflarınız kalıcı olarak silinecek. Sipariş tutarları yasal saklama için kişisel bilgilerden arındırılarak tutulur.", confirmText: "Hesabı sil", danger: true });
    if (!ok) return;
    try {
      await api("/me", { method: "DELETE", json: { password: $("#account-delete-password").value } });
      localStorage.removeItem(cartKey());
      state.cart = {};
      clearSession();
      toast("Hesabınız silindi.");
    } catch (err) { toast(err.message, true); }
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
    if (typeof hideTool === 'function') hideTool();
    await syncHelpNestWidget();
  };
  $("#support-messages").onclick = (e) => {
    const q = e.target.closest("[data-quick]");
    if (!q) return;
    $("#support-input").value = q.dataset.quick;
    $("#support-form").requestSubmit();
  };
  $("#support-form").onsubmit = async (e) => {
    e.preventDefault();
    const val = $("#support-input").value.trim();
    if (!val) return;
    $("#support-input").value = "";
    const log = $("#support-messages");
    log.insertAdjacentHTML("beforeend", `<div class="msg user">${esc(val)}</div><div class="msg bot typing"><span class="who">NestAI</span>Düşünüyor...</div>`);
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
