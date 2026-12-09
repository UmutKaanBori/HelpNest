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
  adminTab: "returns",
  adminReturnFilter: "ALL",
  checkoutSig: "",
  checkoutKey: "",
  photoCache: new Map(),
  supportTicket: sessionStorage.getItem("manavSupportTicket") || "",
  supportPollTimer: null,
};

const $ = (sel) => document.querySelector(sel);
const $$ = (sel) => Array.from(document.querySelectorAll(sel));

function esc(value) {
  return String(value ?? "").replace(/[&<>"']/g, (ch) => ({
    "&": "&amp;",
    "<": "&lt;",
    ">": "&gt;",
    '"': "&quot;",
    "'": "&#39;",
  })[ch]);
}

function formatTL(tl) {
  return `${Number(tl || 0).toLocaleString("tr-TR", { minimumFractionDigits: 2, maximumFractionDigits: 2 })} TL`;
}

function toast(message, isError = false) {
  const el = document.createElement("div");
  el.className = `toast${isError ? " error" : ""}`;
  el.textContent = message;
  $("#toast-container").appendChild(el);
  setTimeout(() => el.remove(), 3800);
}

async function api(path, options = {}) {
  const headers = { ...(options.headers || {}) };
  if (state.token) {
    headers.Authorization = `Bearer ${state.token}`;
  }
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
    if (res.status === 401 && state.token && !path.startsWith("/giris") && !path.startsWith("/passkey/giris")) {
      clearSession();
    }
    const msg = typeof data === "object" && data?.detail ? data.detail : "İşlem başarısız.";
    throw new Error(msg);
  }
  return data;
}

async function loadAuthorizedPhoto(filename, imgEl) {
  if (!filename || !imgEl) return;
  if (state.photoCache.has(filename)) {
    imgEl.src = state.photoCache.get(filename);
    return;
  }
  try {
    const res = await fetch(`/iade-foto/${encodeURIComponent(filename)}`, {
      headers: { Authorization: `Bearer ${state.token}` },
    });
    if (!res.ok) return;
    const url = URL.createObjectURL(await res.blob());
    state.photoCache.set(filename, url);
    imgEl.src = url;
  } catch {
    // ignore preview failure
  }
}

/* ================= WebAuthn Helpers (Base64URL fallback included) ================= */
function b64urlToBuf(str) {
  const pad = "=".repeat((4 - (str.length % 4)) % 4);
  const bin = atob((str + pad).replace(/-/g, "+").replace(/_/g, "/"));
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  return bytes.buffer;
}

function bufToB64url(buf) {
  const bytes = new Uint8Array(buf);
  let bin = "";
  for (let i = 0; i < bytes.length; i++) bin += String.fromCharCode(bytes[i]);
  return btoa(bin).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function toCreationOptions(opts) {
  if (typeof PublicKeyCredential.parseCreationOptionsFromJSON === "function") {
    return PublicKeyCredential.parseCreationOptionsFromJSON(opts);
  }
  return {
    ...opts,
    challenge: b64urlToBuf(opts.challenge),
    user: { ...opts.user, id: b64urlToBuf(opts.user.id) },
    excludeCredentials: (opts.excludeCredentials || []).map((c) => ({ ...c, id: b64urlToBuf(c.id) })),
  };
}

function toRequestOptions(opts) {
  if (typeof PublicKeyCredential.parseRequestOptionsFromJSON === "function") {
    return PublicKeyCredential.parseRequestOptionsFromJSON(opts);
  }
  return {
    ...opts,
    challenge: b64urlToBuf(opts.challenge),
    allowCredentials: (opts.allowCredentials || []).map((c) => ({ ...c, id: b64urlToBuf(c.id) })),
  };
}

function serializeCredential(cred) {
  if (typeof cred.toJSON === "function") return cred.toJSON();
  const resp = cred.response;
  const serialized = {
    id: cred.id,
    rawId: bufToB64url(cred.rawId),
    type: cred.type,
    authenticatorAttachment: cred.authenticatorAttachment || null,
    clientExtensionResults: cred.getClientExtensionResults ? cred.getClientExtensionResults() : {},
    response: {
      clientDataJSON: bufToB64url(resp.clientDataJSON),
    },
  };
  if (resp.attestationObject) {
    serialized.response.attestationObject = bufToB64url(resp.attestationObject);
    if (resp.getTransports) serialized.response.transports = resp.getTransports();
  }
  if (resp.authenticatorData) {
    serialized.response.authenticatorData = bufToB64url(resp.authenticatorData);
    serialized.response.signature = bufToB64url(resp.signature);
    if (resp.userHandle) serialized.response.userHandle = bufToB64url(resp.userHandle);
  }
  return serialized;
}

function checkOriginForWebAuthn() {
  if (location.hostname !== "localhost") {
    $("#origin-banner").classList.remove("hidden");
    return false;
  }
  $("#origin-banner").classList.add("hidden");
  return true;
}

function explainWebAuthnError(err) {
  if (!err) return "Biyometrik doğrulama tamamlanamadı.";
  if (err.name === "NotAllowedError") return "Yüz doğrulama iptal edildi veya cihazda kayıtlı anahtar bulunamadı.";
  if (err.name === "SecurityError") return "Güvenlik hatası: Uygulamayı http://localhost:8000 üzerinden açın.";
  if (err.name === "InvalidStateError") return "Bu cihaz için zaten bir Passkey kayıtlı.";
  return err.message || "Doğrulama hatası.";
}

/* ================= Auth & Session ================= */
function saveSession(sessionData, preferredView = null) {
  state.token = sessionData.token;
  state.user = sessionData;
  localStorage.setItem("manav_token", state.token);
  enterApp(preferredView || (sessionData.rol === "admin" ? "admin" : "store"));
}

function clearSession() {
  state.token = "";
  state.user = null;
  localStorage.removeItem("manav_token");
  if (state.supportPollTimer) clearInterval(state.supportPollTimer);
  $("#app-shell").classList.add("hidden");
  $("#auth-screen").classList.remove("hidden");
}

function setPasskeyStatus(msg, isError = false) {
  const box = $("#passkey-status-box");
  if (!msg) {
    box.classList.add("hidden");
    return;
  }
  box.textContent = msg;
  box.className = `passkey-status${isError ? " error" : ""}`;
}

async function handlePasskeyLogin(emailHint = "", preferAdmin = false) {
  if (!window.PublicKeyCredential) {
    setPasskeyStatus("Bu tarayıcı WebAuthn / Passkey desteklemiyor.", true);
    return;
  }
  if (!checkOriginForWebAuthn()) {
    setPasskeyStatus("Passkey için önce yukarıdaki düğmeden localhost'a geçin.", true);
    return;
  }
  setPasskeyStatus("Cihazınızdan yüz doğrulaması / biyometrik onay bekleniyor...");
  try {
    const start = await api("/passkey/giris/baslat", {
      method: "POST",
      json: emailHint ? { email: emailHint } : {},
    });
    const publicKey = toRequestOptions(start.options);
    const credential = await navigator.credentials.get({ publicKey });
    const session = await api("/passkey/giris/tamamla", {
      method: "POST",
      json: { ticket: start.ticket, credential: serializeCredential(credential) },
    });
    setPasskeyStatus("");
    toast("Yüz doğrulama ile giriş başarılı!");
    saveSession(session, preferAdmin && session.rol === "admin" ? "admin" : null);
  } catch (err) {
    setPasskeyStatus(explainWebAuthnError(err), true);
  }
}

async function enrollPasskey(labelInput = "Yüz Doğrulama / Passkey") {
  if (!window.PublicKeyCredential) {
    toast("Bu tarayıcı Passkey desteklemiyor.", true);
    return;
  }
  if (!checkOriginForWebAuthn()) {
    toast("Passkey kaydı için http://localhost:8000 adresini kullanın.", true);
    return;
  }
  const feedback = $("#enroll-feedback");
  if (feedback) {
    feedback.textContent = "Yüz doğrulama / cihaz onayı bekleniyor...";
    feedback.className = "passkey-status";
  }
  try {
    const start = await api("/passkey/kayit/baslat", { method: "POST" });
    const publicKey = toCreationOptions(start.options);
    const credential = await navigator.credentials.create({ publicKey });
    await api("/passkey/kayit/tamamla", {
      method: "POST",
      json: {
        ticket: start.ticket,
        label: labelInput || "Yüz Doğrulama / Passkey",
        credential: serializeCredential(credential),
      },
    });
    state.user.passkey = true;
    state.user.auth_method = "passkey_uv";
    updateUserHeader();
    if (feedback) {
      feedback.textContent = "Yüz doğrulamalı Passkey başarıyla kaydedildi!";
      feedback.className = "passkey-status";
    }
    toast("Passkey / Yüz Doğrulama tanımlandı!");
    await loadPasskeys();
  } catch (err) {
    const msg = explainWebAuthnError(err);
    if (feedback) {
      feedback.textContent = msg;
      feedback.className = "passkey-status error";
    }
    toast(msg, true);
  }
}

/* ================= Navigation & Shell ================= */
function updateUserHeader() {
  const u = state.user;
  if (!u) return;
  $("#user-name").textContent = u.ad;
  $("#user-avatar").textContent = (u.ad || "U").trim().charAt(0).toUpperCase();
  $("#user-auth-badge").textContent =
    u.auth_method === "passkey_uv" ? "🛡️ Yüz Doğrulama" : (u.rol === "admin" ? "Site Sahibi" : "Müşteri");
  $("#nav-admin-btn").classList.toggle("hidden", u.rol !== "admin");
}

async function enterApp(initialView = "store") {
  $("#auth-screen").classList.add("hidden");
  $("#app-shell").classList.remove("hidden");
  updateUserHeader();
  await Promise.all([refreshWallet(), loadProducts()]);
  renderCart();
  switchView(initialView);
  initSupportWidget();
}

function switchView(viewName) {
  if (viewName === "admin" && state.user?.rol !== "admin") {
    viewName = "store";
  }
  state.view = viewName;
  $$(".view").forEach((v) => v.classList.add("hidden"));
  $(`#view-${viewName}`).classList.remove("hidden");
  $$(".nav-pill").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.nav === viewName);
  });
  $("#main-nav").classList.remove("open");

  if (viewName === "orders") loadOrders();
  if (viewName === "returns") loadReturnsView();
  if (viewName === "security") loadPasskeys();
  if (viewName === "admin") loadAdminDashboard();
}

async function refreshWallet() {
  try {
    const data = await api("/cuzdan");
    state.walletKurus = data.kurus || 0;
    $("#wallet-balance").textContent = formatTL(state.walletKurus / 100);
    updateCartSummary();
  } catch {
    // ignore wallet poll error
  }
}

/* ================= Store & Cart ================= */
async function loadProducts() {
  state.products = await api("/urunler");
  $("#hero-product-count").textContent = String(state.products.length);
  renderCategoryChips();
  renderProducts();
}

function renderCategoryChips() {
  const cats = ["Hepsi", ...new Set(state.products.map((p) => p.kategori))];
  $("#category-chips").innerHTML = cats
    .map(
      (c) =>
        `<button class="chip ${state.category === c ? "active" : ""}" data-cat="${esc(c)}" type="button">${esc(c)}</button>`
    )
    .join("");
}

function renderProducts() {
  let list = state.products.filter((p) => {
    const catOk = state.category === "Hepsi" || p.kategori === state.category;
    const q = state.search.trim().toLowerCase();
    const searchOk = !q || p.ad.toLowerCase().includes(q) || p.kategori.toLowerCase().includes(q);
    return catOk && searchOk;
  });

  if (state.sort === "price-asc") list = [...list].sort((a, b) => a.fiyat - b.fiyat);
  if (state.sort === "price-desc") list = [...list].sort((a, b) => b.fiyat - a.fiyat);
  if (state.sort === "name") list = [...list].sort((a, b) => a.ad.localeCompare(b.ad, "tr"));

  const grid = $("#product-grid");
  if (!list.length) {
    grid.innerHTML = `<div class="empty-state">Aramanızla eşleşen ürün bulunamadı.</div>`;
    return;
  }

  const aiSupportedSet = new Set(["Elma", "Muz", "Salatalık", "Biber", "Patates"]);
  grid.innerHTML = list
    .map((p) => {
      const qty = state.qtyDraft[p.id] || 1;
      const hasAi = Boolean(p.sinif_anahtari) || aiSupportedSet.has(p.ad);
      return `
      <article class="product-card">
        <div class="product-art">
          <span>${esc(p.emoji)}</span>
          ${hasAi ? `<span class="ai-tag">AI İade</span>` : ""}
        </div>
        <div class="product-info">
          <div>
            <h3>${esc(p.ad)}</h3>
            <span class="product-cat">${esc(p.kategori)}</span>
          </div>
          <span class="product-price">${formatTL(p.fiyat)}</span>
        </div>
        <div class="product-actions">
          <div class="qty-stepper">
            <button type="button" data-qty-dec="${p.id}">-</button>
            <span>${qty}</span>
            <button type="button" data-qty-inc="${p.id}">+</button>
          </div>
          <button class="btn btn-primary btn-sm" style="flex:1" type="button" data-add-cart="${p.id}">
            Sepete Ekle
          </button>
        </div>
      </article>`;
    })
    .join("");
}

function saveCart() {
  localStorage.setItem("manav_cart", JSON.stringify(state.cart));
  renderCart();
}

function renderCart() {
  const entries = Object.entries(state.cart).filter(([, qty]) => qty > 0);
  const totalCount = entries.reduce((sum, [, qty]) => sum + qty, 0);
  $("#cart-count").textContent = String(totalCount);

  const container = $("#cart-items");
  if (!entries.length) {
    container.innerHTML = `<div class="empty-state">Sepetiniz şu an boş. Mağazadan taze ürün ekleyin.</div>`;
    updateCartSummary();
    return;
  }

  const map = new Map(state.products.map((p) => [String(p.id), p]));
  container.innerHTML = entries
    .map(([uid, qty]) => {
      const p = map.get(String(uid));
      if (!p) return "";
      return `
      <div class="cart-item">
        <div>
          <strong>${esc(p.emoji)} ${esc(p.ad)}</strong>
          <div style="font-size:0.84rem;color:var(--ink-muted)">${qty} x ${formatTL(p.fiyat)}</div>
        </div>
        <div style="display:flex;align-items:center;gap:8px">
          <strong>${formatTL(p.fiyat * qty)}</strong>
          <button class="btn btn-xs btn-danger" type="button" data-remove-cart="${uid}">Sil</button>
        </div>
      </div>`;
    })
    .join("");
  updateCartSummary();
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
  $("#cart-remaining").textContent = formatTL(remaining);
  $("#checkout-btn").disabled = total <= 0 || remaining < 0;
}

function openCartDrawer(open) {
  $("#cart-drawer").classList.toggle("open", open);
  $("#cart-backdrop").classList.toggle("hidden", !open);
}

async function submitCheckout() {
  const items = Object.entries(state.cart)
    .filter(([, qty]) => qty > 0)
    .map(([uid, adet]) => ({ urun_id: Number(uid), adet: Number(adet) }));
  if (!items.length) return;

  const sig = JSON.stringify(items);
  if (state.checkoutSig !== sig) {
    state.checkoutSig = sig;
    state.checkoutKey = crypto.randomUUID ? crypto.randomUUID() : String(Date.now());
  }

  const btn = $("#checkout-btn");
  btn.disabled = true;
  try {
    const res = await api("/siparis", {
      method: "POST",
      headers: { "Idempotency-Key": state.checkoutKey },
      json: { kullanici_id: state.user.id, kalemler: items },
    });
    state.cart = {};
    state.checkoutSig = "";
    state.checkoutKey = "";
    saveCart();
    openCartDrawer(false);
    await refreshWallet();
    toast(`Sipariş #${res.siparis_id} oluşturuldu!`);
  } catch (err) {
    toast(err.message, true);
  } finally {
    btn.disabled = false;
  }
}

/* ================= Orders & Returns ================= */
function statusBadge(status) {
  if (status === "ONAYLANDI") return `<span class="badge badge-emerald">Onaylandı</span>`;
  if (status === "INCELEMEDE") return `<span class="badge badge-amber">İncelemede</span>`;
  if (status === "REDDEDILDI") return `<span class="badge badge-danger">Reddedildi</span>`;
  return `<span class="badge badge-slate">${esc(status)}</span>`;
}

async function loadOrders() {
  const list = $("#orders-list");
  list.innerHTML = `<div class="empty-state">Siparişler yükleniyor...</div>`;
  try {
    const orders = await api(`/siparisler/${state.user.id}`);
    if (!orders.length) {
      list.innerHTML = `<div class="empty-state">Henüz siparişiniz bulunmuyor.</div>`;
      return;
    }
    list.innerHTML = orders
      .map(
        (s) => `
      <div class="order-card">
        <div class="order-head">
          <div>
            <strong>Sipariş #${s.id}</strong>
            <span style="color:var(--ink-muted);margin-left:8px;font-size:0.86rem">${esc(s.tarih)}</span>
          </div>
          <strong>${formatTL(s.toplam)}</strong>
        </div>
        ${s.kalemler
          .map(
            (k) => `
          <div class="order-line">
            <span>${esc(k.emoji)} ${esc(k.urun_ad)} × ${k.adet}</span>
            <span>${k.iade_durumu ? statusBadge(k.iade_durumu) : formatTL(k.birim_fiyat * k.adet)}</span>
          </div>`
          )
          .join("")}
      </div>`
      )
      .join("");
  } catch (err) {
    list.innerHTML = `<div class="empty-state">${esc(err.message)}</div>`;
  }
}

async function loadReturnsView() {
  const [orders, myReturns] = await Promise.all([
    api(`/siparisler/${state.user.id}`),
    api(`/iadelerim/${state.user.id}`),
  ]);

  const select = $("#return-item-select");
  const eligible = [];
  for (const s of orders) {
    for (const k of s.kalemler) {
      if (!k.iade_durumu) {
        eligible.push({ id: k.id, label: `Sipariş #${s.id} · ${k.emoji} ${k.urun_ad} × ${k.adet}` });
      }
    }
  }
  const hasEligible = eligible.length > 0;
  $("#return-empty-notice").classList.toggle("hidden", hasEligible);
  $("#form-return").classList.toggle("hidden", !hasEligible);
  select.innerHTML = eligible.map((e) => `<option value="${e.id}">${esc(e.label)}</option>`).join("");

  const list = $("#my-returns-list");
  if (!myReturns.length) {
    list.innerHTML = `<div class="empty-state">Henüz iade talebiniz yok.</div>`;
    return;
  }
  list.innerHTML = myReturns
    .map(
      (r) => `
    <div class="return-history-item">
      <img class="return-thumb" data-photo="${esc(r.foto_adi)}" alt="${esc(r.urun_ad)}" />
      <div style="flex:1">
        <div class="card-row-between">
          <strong>${esc(r.urun_ad)}</strong>
          ${statusBadge(r.karar)}
        </div>
        <div style="font-size:0.84rem;color:var(--ink-muted);margin-top:4px">${esc(r.aciklama)}</div>
        <div style="font-size:0.78rem;color:var(--ink-muted);margin-top:3px">
          ${esc(r.tarih)} · AI: ${esc(r.ai_tahmin)} (${Math.round((r.guven || 0) * 100)}%)
        </div>
      </div>
    </div>`
    )
    .join("");
  list.querySelectorAll("img[data-photo]").forEach((img) => loadAuthorizedPhoto(img.dataset.photo, img));
}

async function loadPasskeys() {
  try {
    const items = await api("/passkey/liste");
    $("#passkey-count-pill").textContent = `${items.length} kayıtlı`;
    const list = $("#passkey-list");
    if (!items.length) {
      list.innerHTML = `<div class="empty-state">Henüz kayıtlı bir Passkey / Yüz Doğrulama anahtarınız yok.</div>`;
      return;
    }
    list.innerHTML = items
      .map(
        (pk) => `
      <div class="passkey-item">
        <div>
          <strong>🛡️ ${esc(pk.label)}</strong>
          <div style="font-size:0.8rem;color:var(--ink-muted)">
            ${pk.user_verified ? "Biyometrik / Yüz Doğrulama (UV)" : "Cihaz Anahtarı"} · ${esc(pk.created_at || "Yeni")}
          </div>
        </div>
        <button class="btn btn-xs btn-danger" type="button" data-del-pk="${pk.id}">Kaldır</button>
      </div>`
      )
      .join("");
  } catch (err) {
    toast(err.message, true);
  }
}

/* ================= Admin Dashboard ================= */
async function loadAdminDashboard() {
  try {
    const [returns, support, policies, orders, products] = await Promise.all([
      api("/iadeler"),
      api("/yonetim/destek"),
      api("/yonetim/politikalar"),
      api("/yonetim/siparisler"),
      api("/urunler"),
    ]);
    state.products = products;
    const pendingCount = returns.filter((r) => r.karar === "INCELEMEDE").length;
    const revenue = orders.reduce((sum, o) => sum + Number(o.toplam || 0), 0);
    const stats = support.ozet || {};
    const aiRate = stats.gorusme ? `%${((100 * stats.cozulen) / stats.gorusme).toFixed(0)}` : "-";

    $("#admin-kpis").innerHTML = `
      <div class="kpi-card"><span>Toplam Sipariş / Ciro</span><strong>${orders.length} · ${formatTL(revenue)}</strong></div>
      <div class="kpi-card"><span>İnceleme Bekleyen İade</span><strong>${pendingCount}</strong></div>
      <div class="kpi-card"><span>Aktif Destek Kuyruğu</span><strong>${support.kuyruk.length}</strong></div>
      <div class="kpi-card"><span>AI Çözüm Oranı</span><strong>${aiRate}</strong></div>
    `;

    renderAdminReturns(returns);
    renderAdminSupport(support.kuyruk, policies);
    renderAdminCatalog(products);
    renderAdminOrders(orders);
  } catch (err) {
    toast(err.message, true);
  }
}

function renderAdminReturns(returns) {
  const filtered =
    state.adminReturnFilter === "ALL"
      ? returns
      : returns.filter((r) => r.karar === state.adminReturnFilter);
  const grid = $("#admin-returns-list");
  if (!filtered.length) {
    grid.innerHTML = `<div class="empty-state">Seçili filtrede iade talebi yok.</div>`;
    return;
  }
  grid.innerHTML = filtered
    .map((r) => {
      const confPct = Math.round((r.guven || 0) * 100);
      return `
      <article class="admin-return-card">
        <img class="admin-return-photo" data-photo="${esc(r.foto_adi)}" alt="${esc(r.urun_ad)}" />
        <div class="admin-return-body">
          <div class="card-row-between">
            <strong>${esc(r.musteri)} · ${esc(r.urun_ad)}</strong>
            ${statusBadge(r.karar)}
          </div>
          <div style="font-size:0.84rem;color:var(--ink-muted)">${esc(r.tarih)} · ${esc(r.aciklama)}</div>
          <div>
            <div class="card-row-between" style="font-size:0.82rem">
              <span>AI: <strong>${esc(r.ai_tahmin)}</strong></span>
              <span>%${confPct}</span>
            </div>
            <div class="confidence-track"><div class="confidence-fill" style="width:${confPct}%"></div></div>
          </div>
          ${
            r.karar === "INCELEMEDE"
              ? `<div class="admin-return-actions">
                   <button class="btn btn-success btn-sm" type="button" data-review-id="${r.id}" data-decision="ONAYLANDI">✓ Onayla</button>
                   <button class="btn btn-danger btn-sm" type="button" data-review-id="${r.id}" data-decision="REDDEDILDI">✕ Reddet</button>
                 </div>`
              : ""
          }
        </div>
      </article>`;
    })
    .join("");
  grid.querySelectorAll("img[data-photo]").forEach((img) => loadAuthorizedPhoto(img.dataset.photo, img));
}

function renderAdminSupport(queue, policies) {
  const queueEl = $("#admin-support-queue");
  if (!queue.length) {
    queueEl.innerHTML = `<div class="empty-state">Şu an temsilci bekleyen görüşme yok.</div>`;
  } else {
    queueEl.innerHTML = queue
      .map(
        (t) => `
      <div class="support-ticket-card">
        <div class="card-row-between">
          <strong>Görüşme #${esc(t.id.slice(0, 6))}</strong>
          <button class="btn btn-xs btn-danger" type="button" data-close-ticket="${esc(t.id)}">Kapat</button>
        </div>
        <div class="ticket-log">
          ${t.gecmis.map((m) => `<div><strong>${esc(m.who)}:</strong> ${esc(m.message)}</div>`).join("")}
        </div>
        <div style="display:flex;gap:8px">
          <input type="text" placeholder="Temsilci yanıtı yazın..." data-reply-input="${esc(t.id)}" style="flex:1" />
          <button class="btn btn-primary btn-sm" type="button" data-reply-btn="${esc(t.id)}">Gönder</button>
        </div>
      </div>`
      )
      .join("");
  }

  const polEl = $("#admin-policies-list");
  polEl.innerHTML = policies
    .map(
      (p) => `
    <div class="passkey-item">
      <div>
        <strong>${esc(p.title)}</strong>
        <div style="font-size:0.8rem;color:var(--ink-muted)">Anahtar: ${esc(p.keywords)}</div>
        <div style="font-size:0.84rem;margin-top:4px">${esc(p.answer)}</div>
      </div>
      <button class="btn btn-xs btn-danger" type="button" data-del-policy="${p.id}">Sil</button>
    </div>`
    )
    .join("");
}

function renderAdminCatalog(products) {
  $("#admin-catalog-list").innerHTML = products
    .map(
      (p) => `
    <div class="catalog-row">
      <span style="font-size:1.4rem">${esc(p.emoji)}</span>
      <div style="flex:1;min-width:120px">
        <strong>${esc(p.ad)}</strong>
        <div style="font-size:0.78rem;color:var(--ink-muted)">${esc(p.kategori)}</div>
      </div>
      <input type="number" step="0.5" min="1" value="${p.fiyat}" style="width:92px" data-price-input="${p.id}" aria-label="Fiyat" />
      <input type="text" value="${esc(p.sinif_anahtari || "")}" placeholder="AI anahtarı" style="width:110px" data-key-input="${p.id}" aria-label="AI anahtarı" />
      <button class="btn btn-outline btn-sm" type="button" data-save-prod="${p.id}">Güncelle</button>
    </div>`
    )
    .join("");
}

function renderAdminOrders(orders) {
  const el = $("#admin-orders-list");
  if (!orders.length) {
    el.innerHTML = `<div class="empty-state">Henüz sipariş yok.</div>`;
    return;
  }
  el.innerHTML = orders
    .map(
      (s) => `
    <div class="order-card">
      <div class="order-head">
        <div>
          <strong>Sipariş #${s.id} · ${esc(s.musteri)}</strong>
          <span style="color:var(--ink-muted);margin-left:8px;font-size:0.84rem">${esc(s.musteri_email)} · ${esc(s.tarih)}</span>
        </div>
        <strong>${formatTL(s.toplam)}</strong>
      </div>
      ${s.kalemler
        .map(
          (k) => `
        <div class="order-line">
          <span>${esc(k.emoji)} ${esc(k.urun_ad)} × ${k.adet}</span>
          <span>${k.iade_durumu ? statusBadge(k.iade_durumu) : formatTL(k.birim_fiyat * k.adet)}</span>
        </div>`
        )
        .join("")}
    </div>`
    )
    .join("");
}

/* ================= Embedded Support Chat Widget ================= */
async function initSupportWidget() {
  if (!state.supportTicket) {
    const started = await api("/widget/start", { method: "POST" });
    state.supportTicket = started.ticket;
    sessionStorage.setItem("manavSupportTicket", state.supportTicket);
  }
  await syncSupportWidget();
  if (state.supportPollTimer) clearInterval(state.supportPollTimer);
  state.supportPollTimer = setInterval(() => {
    if (!$("#support-popover").classList.contains("hidden")) {
      syncSupportWidget().catch(() => {});
    }
  }, 4000);
}

async function syncSupportWidget(extra = {}) {
  if (!state.supportTicket) return;
  const rows = await api("/widget/chat", {
    method: "POST",
    json: { ticket: state.supportTicket, ...extra },
  });
  const st = await api("/widget/status", {
    method: "POST",
    json: { ticket: state.supportTicket },
  });
  const msgEl = $("#support-messages");
  msgEl.innerHTML = rows.length
    ? rows
        .map(
          (r) =>
            `<div class="chat-bubble ${r.who === "Müşteri" ? "user" : "bot"}"><strong>${esc(r.who)}:</strong> ${esc(r.message)}</div>`
        )
        .join("")
    : `<div class="chat-bubble bot">Merhaba! Fatura, iade veya temsilci talebi hakkında soru sorabilirsiniz.</div>`;
  msgEl.scrollTop = msgEl.scrollHeight;

  $("#support-state-label").textContent = st.state;
  const closed = st.state === "Çözüldü" || st.state === "Temsilci kapattı";
  $("#support-input").disabled = closed;
  $("#support-extra-bar").classList.toggle("hidden", !rows.length);
  $("#support-resolved-btn").classList.toggle("hidden", st.state !== "AI");
  $("#support-rate-select").classList.toggle("hidden", st.state === "AI");
  if (st.rating) $("#support-rate-select").value = String(st.rating);
}

/* ================= Event Wiring ================= */
function bindEvents() {
  $("#switch-localhost-btn").onclick = () => {
    const portPart = location.port ? `:${location.port}` : "";
    location.href = `${location.protocol}//localhost${portPart}${location.pathname}`;
  };

  $$(".auth-tab").forEach((tab) => {
    tab.onclick = () => {
      $$(".auth-tab").forEach((t) => t.classList.remove("active"));
      tab.classList.add("active");
      const mode = tab.dataset.authTab;
      $("#form-login").classList.toggle("hidden", mode !== "login");
      $("#form-register").classList.toggle("hidden", mode !== "register");
      $("#form-owner").classList.toggle("hidden", mode !== "owner");
    };
  });

  $("#btn-passkey-login").onclick = () => handlePasskeyLogin("", false);
  $("#btn-owner-passkey").onclick = () =>
    handlePasskeyLogin($("#owner-email").value.trim(), true);

  $("#form-login").onsubmit = async (e) => {
    e.preventDefault();
    try {
      const data = await api("/giris", {
        method: "POST",
        json: { email: $("#login-email").value, sifre: $("#login-pass").value },
      });
      saveSession(data);
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#form-register").onsubmit = async (e) => {
    e.preventDefault();
    try {
      const data = await api("/kayit", {
        method: "POST",
        json: {
          ad: $("#reg-name").value,
          username: $("#reg-user").value,
          sifre: $("#reg-pass").value,
        },
      });
      toast("Hoş geldiniz! 1.000 TL demo bakiyeniz tanımlandı.");
      saveSession(data, "store");
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#form-owner").onsubmit = async (e) => {
    e.preventDefault();
    try {
      const data = await api("/giris", {
        method: "POST",
        json: { email: $("#owner-email").value, sifre: $("#owner-pass").value },
      });
      saveSession(data, data.rol === "admin" ? "admin" : "store");
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#mobile-menu-btn").onclick = () => $("#main-nav").classList.toggle("open");
  $$("[data-nav]").forEach((el) => {
    el.onclick = (e) => {
      e.preventDefault();
      switchView(el.dataset.nav);
    };
  });

  $("#logout-btn").onclick = async () => {
    try {
      await api("/cikis", { method: "POST" });
    } catch {
      // ignore
    }
    clearSession();
  };

  $("#category-chips").onclick = (e) => {
    const btn = e.target.closest("[data-cat]");
    if (!btn) return;
    state.category = btn.dataset.cat;
    renderCategoryChips();
    renderProducts();
  };
  $("#store-search").oninput = (e) => {
    state.search = e.target.value;
    renderProducts();
  };
  $("#store-sort").onchange = (e) => {
    state.sort = e.target.value;
    renderProducts();
  };

  $("#product-grid").onclick = (e) => {
    const inc = e.target.closest("[data-qty-inc]");
    if (inc) {
      const id = inc.dataset.qtyInc;
      state.qtyDraft[id] = Math.min(10, (state.qtyDraft[id] || 1) + 1);
      renderProducts();
      return;
    }
    const dec = e.target.closest("[data-qty-dec]");
    if (dec) {
      const id = dec.dataset.qtyDec;
      state.qtyDraft[id] = Math.max(1, (state.qtyDraft[id] || 1) - 1);
      renderProducts();
      return;
    }
    const add = e.target.closest("[data-add-cart]");
    if (add) {
      const id = add.dataset.addCart;
      const qty = state.qtyDraft[id] || 1;
      state.cart[id] = (state.cart[id] || 0) + qty;
      state.qtyDraft[id] = 1;
      saveCart();
      renderProducts();
      const prod = state.products.find((p) => String(p.id) === String(id));
      toast(`${prod ? prod.ad : "Ürün"} (${qty} adet) sepete eklendi.`);
    }
  };

  $("#cart-open-btn").onclick = () => openCartDrawer(true);
  $("#cart-close-btn").onclick = () => openCartDrawer(false);
  $("#cart-backdrop").onclick = () => openCartDrawer(false);
  $("#cart-items").onclick = (e) => {
    const btn = e.target.closest("[data-remove-cart]");
    if (!btn) return;
    delete state.cart[btn.dataset.removeCart];
    saveCart();
  };
  $("#checkout-btn").onclick = submitCheckout;

  $("#refresh-orders-btn").onclick = loadOrders;

  $("#return-photo-input").onchange = (e) => {
    const file = e.target.files?.[0];
    if (!file) return;
    $("#return-preview-wrap").classList.add("hidden");
    const img = $("#return-preview-img");
    img.src = URL.createObjectURL(file);
    img.classList.remove("hidden");
  };

  $("#form-return").onsubmit = async (e) => {
    e.preventDefault();
    const file = $("#return-photo-input").files?.[0];
    if (!file) {
      toast("Lütfen ürün fotoğrafı seçin.", true);
      return;
    }
    const btn = $("#return-submit-btn");
    btn.disabled = true;
    btn.textContent = "YOLO modeli analiz ediyor...";
    try {
      const fd = new FormData();
      fd.append("kalem_id", $("#return-item-select").value);
      fd.append("kullanici_id", String(state.user.id));
      fd.append("foto", file);
      const res = await api("/iade", { method: "POST", body: fd });
      const confPct = Math.round((res.guven || 0) * 100);
      const box = $("#return-result-card");
      box.classList.remove("hidden");
      box.innerHTML = `
        <div class="card-row-between">
          <strong>Karar: ${esc(res.karar)}</strong>
          ${statusBadge(res.karar)}
        </div>
        <p style="margin:8px 0 4px">${esc(res.aciklama)}</p>
        <div style="font-size:0.84rem;color:var(--ink-muted)">Model Tahmini: <strong>${esc(res.tahmin)}</strong> (%${confPct})</div>
        <div class="confidence-track"><div class="confidence-fill" style="width:${confPct}%"></div></div>
      `;
      await Promise.all([refreshWallet(), loadReturnsView()]);
      toast(`İade sonucu: ${res.karar}`);
    } catch (err) {
      toast(err.message, true);
    } finally {
      btn.disabled = false;
      btn.textContent = "Fotoğrafı Analiz Et & İade Gönder";
    }
  };

  $("#btn-enroll-passkey").onclick = () =>
    enrollPasskey($("#passkey-label-input").value.trim());
  $("#admin-quick-passkey-btn").onclick = () => switchView("security");
  $("#passkey-list").onclick = async (e) => {
    const btn = e.target.closest("[data-del-pk]");
    if (!btn) return;
    try {
      await api(`/passkey/${btn.dataset.delPk}`, { method: "DELETE" });
      toast("Passkey kaldırıldı.");
      await loadPasskeys();
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Admin navigation & actions
  $("#admin-refresh-btn").onclick = loadAdminDashboard;
  $$(".admin-tab").forEach((tab) => {
    tab.onclick = () => {
      $$(".admin-tab").forEach((t) => t.classList.remove("active"));
      tab.classList.add("active");
      state.adminTab = tab.dataset.adminTab;
      $$(".admin-panel").forEach((p) => p.classList.add("hidden"));
      $(`#admin-panel-${state.adminTab}`).classList.remove("hidden");
    };
  });

  $("#admin-return-filters").onclick = (e) => {
    const chip = e.target.closest("[data-rfilter]");
    if (!chip) return;
    $$("#admin-return-filters .chip").forEach((c) => c.classList.remove("active"));
    chip.classList.add("active");
    state.adminReturnFilter = chip.dataset.rfilter;
    loadAdminDashboard();
  };

  $("#admin-returns-list").onclick = async (e) => {
    const btn = e.target.closest("[data-review-id]");
    if (!btn) return;
    const fd = new FormData();
    fd.append("karar", btn.dataset.decision);
    try {
      await api(`/iade/${btn.dataset.reviewId}/karar`, { method: "POST", body: fd });
      toast(`İade kararı güncellendi: ${btn.dataset.decision}`);
      await loadAdminDashboard();
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#admin-support-queue").onclick = async (e) => {
    const closeBtn = e.target.closest("[data-close-ticket]");
    if (closeBtn) {
      await api("/yonetim/kapat", { method: "POST", json: { ticket: closeBtn.dataset.closeTicket } });
      toast("Görüşme kapatıldı.");
      loadAdminDashboard();
      return;
    }
    const replyBtn = e.target.closest("[data-reply-btn]");
    if (replyBtn) {
      const ticket = replyBtn.dataset.replyBtn;
      const input = $(`[data-reply-input="${ticket}"]`);
      if (!input.value.trim()) return;
      await api("/yonetim/yanit", { method: "POST", json: { ticket, message: input.value.trim() } });
      toast("Yanıt gönderildi.");
      loadAdminDashboard();
    }
  };

  $("#form-policy").onsubmit = async (e) => {
    e.preventDefault();
    try {
      await api("/yonetim/politika", {
        method: "POST",
        json: {
          title: $("#pol-title").value.trim(),
          terms: $("#pol-terms").value.trim(),
          text: $("#pol-text").value.trim(),
        },
      });
      e.target.reset();
      toast("Politika kaydedildi.");
      loadAdminDashboard();
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#admin-policies-list").onclick = async (e) => {
    const btn = e.target.closest("[data-del-policy]");
    if (!btn) return;
    await api(`/yonetim/politika/${btn.dataset.delPolicy}`, { method: "DELETE" });
    toast("Politika silindi.");
    loadAdminDashboard();
  };

  $("#form-add-product").onsubmit = async (e) => {
    e.preventDefault();
    try {
      await api("/yonetim/urun", {
        method: "POST",
        json: {
          emoji: $("#new-prod-emoji").value.trim(),
          ad: $("#new-prod-name").value.trim(),
          kategori: $("#new-prod-cat").value,
          fiyat: Number($("#new-prod-price").value),
          sinif_anahtari: $("#new-prod-key").value.trim(),
        },
      });
      e.target.reset();
      $("#new-prod-emoji").value = "🥑";
      toast("Yeni ürün mağazaya eklendi.");
      await loadAdminDashboard();
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#admin-catalog-list").onclick = async (e) => {
    const btn = e.target.closest("[data-save-prod]");
    if (!btn) return;
    const id = btn.dataset.saveProd;
    const price = Number($(`[data-price-input="${id}"]`).value);
    const key = $(`[data-key-input="${id}"]`).value.trim();
    try {
      await api(`/yonetim/urun/${id}`, {
        method: "PATCH",
        json: { fiyat: price, sinif_anahtari: key },
      });
      toast("Ürün güncellendi.");
      await loadProducts();
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Support popover
  $("#support-fab").onclick = () => {
    const pop = $("#support-popover");
    pop.classList.toggle("hidden");
    if (!pop.classList.contains("hidden")) syncSupportWidget().catch(() => {});
  };
  $("#support-close-btn").onclick = () => $("#support-popover").classList.add("hidden");
  $("#support-new-btn").onclick = async () => {
    sessionStorage.removeItem("manavSupportTicket");
    state.supportTicket = "";
    await initSupportWidget();
  };
  $("#support-form").onsubmit = async (e) => {
    e.preventDefault();
    const val = $("#support-input").value.trim();
    if (!val) return;
    $("#support-input").value = "";
    await syncSupportWidget({ message: val });
  };
  $("#support-resolved-btn").onclick = () => syncSupportWidget({ resolved: true });
  $("#support-rate-select").onchange = (e) => {
    if (e.target.value) syncSupportWidget({ rating: Number(e.target.value) });
  };
}

async function bootstrap() {
  checkOriginForWebAuthn();
  bindEvents();
  if (state.token) {
    try {
      const user = await api("/me");
      state.user = user;
      await enterApp(user.rol === "admin" ? "admin" : "store");
      return;
    } catch {
      clearSession();
    }
  }
}

bootstrap();
