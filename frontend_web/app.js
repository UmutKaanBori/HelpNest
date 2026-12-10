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
    if (res.status === 401 && state.token && !path.startsWith("/giris")) {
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

/* ================= Auth & Session ================= */
function saveSession(sessionData) {
  state.token = sessionData.token;
  state.user = sessionData;
  localStorage.setItem("manav_token", state.token);
  enterApp();
}

function clearSession() {
  state.token = "";
  state.user = null;
  state.supportTicket = ""; sessionStorage.removeItem("helpnestStoreTicket");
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
  updateUserHeader();
  await Promise.all([refreshWallet(), loadProducts(), checkStoreWidgetStatus()]);
  renderCart();
  switchView("store");
}

function switchView(viewName) {
  state.view = viewName;
  $$(".view").forEach((v) => v.classList.add("hidden"));
  $(`#view-${viewName}`).classList.remove("hidden");
  $$(".nav-pill").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.nav === viewName);
  });
  $("#main-nav").classList.remove("open");

  if (viewName === "orders") loadOrders();
  if (viewName === "returns") loadReturnsView();
}

async function refreshWallet() {
  try {
    const data = await api("/cuzdan");
    state.walletKurus = data.kurus || 0;
    $("#wallet-balance").textContent = formatTL(state.walletKurus / 100);
    updateCartSummary();
  } catch {
    // ignore
  }
}

/* ================= Store & Cart ================= */
async function loadProducts() {
  state.products = await api("/urunler");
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

  grid.innerHTML = list
    .map((p) => {
      const qty = state.qtyDraft[p.id] || 1;
      return `
      <article class="product-card">
        <div class="product-art">
          <span>${esc(p.emoji)}</span>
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
    container.innerHTML = `<div class="empty-state">Sepetiniz boş.</div>`;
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
    const quote = await api("/magaza/widget/tools/quote_order", {method:"POST",json:{kalemler:items}});
    const suggestions = quote.suggestions.map(s=>`${s.ad} × ${s.adet}: ${formatTL(s.ek_tutar_kurus/100)}`).join("; ");
    if(!confirm(`Ürünler: ${formatTL(quote.subtotal/100)}\nKargo: ${formatTL(quote.shipping/100)}\nToplam: ${formatTL(quote.total/100)}${quote.remaining ? `\nÜcretsiz kargo için ${formatTL(quote.remaining/100)} daha gerekiyor. Öneriler: ${suggestions}` : ""}\nSiparişi onaylıyor musunuz?`)) return;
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
      if (s.durum !== "IPTAL" && (!k.iade_durumu || k.iade_durumu === "VAZGECILDI")) {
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
          ${esc(r.tarih)} · Tahmin: ${esc(r.ai_tahmin)} (%${Math.round((r.guven || 0) * 100)})
        </div>
      </div>
    </div>`
    )
    .join("");
  list.querySelectorAll("img[data-photo]").forEach((img) => loadAuthorizedPhoto(img.dataset.photo, img));
}

/* ================= Store-Specific HelpNest Widget Connection ================= */
async function checkStoreWidgetStatus() {
  try {
    const res = await api("/magaza/widget-durum");
    applyWidgetConnectionState(res);
  } catch {
    applyWidgetConnectionState({ connected: false });
  }
}

function applyWidgetConnectionState(res) {
  state.widgetConnected = Boolean(res.connected && res.config);
  state.widgetConfig = res.config || null;

  const openBtn = $("#widget-key-open-btn");
  const btnText = $("#widget-connect-btn-text");
  const disconnectBtn = $("#widget-disconnect-btn");
  const widgetRoot = $("#helpnest-widget-root");

  if (state.widgetConnected) {
    const cfg = state.widgetConfig;
    openBtn.classList.add("connected");
    btnText.textContent = `Widget Bağlı (${cfg.storeName})`;
    $("#widget-key-input").value = cfg.widgetKey || "";
    $("#widget-connect-desc").textContent =
      `${cfg.storeName} mağazasına özel HelpNest widget'ı aktif (Politika Modeli Doğruluğu: %${cfg.modelAccuracy || 100}).`;
    disconnectBtn.classList.remove("hidden");
    widgetRoot.classList.remove("hidden");

    $("#widget-store-title").textContent = `${cfg.storeName} Canlı Destek`;
    $("#support-fab-label").textContent = `${cfg.storeName} Destek`;
    renderWidgetFaqs(cfg.faqs || []);
    startWidgetPolling();
  } else {
    openBtn.classList.remove("connected");
    btnText.textContent = "Widget API Anahtarı Bağla";
    $("#widget-key-input").value = "";
    $("#widget-connect-desc").textContent =
      "Mağaza sahibi HelpNest panelindeki Şirket Politikaları bölümünden satış sitesini bağlayabilir.";
    disconnectBtn.classList.add("hidden");
    widgetRoot.classList.add("hidden");
    $("#support-popover").classList.add("hidden");
    if (state.supportPollTimer) clearInterval(state.supportPollTimer);
  }
}

function renderWidgetFaqs(faqs) {
  const wrap = $("#widget-faq-chips");
  if (!faqs.length) {
    wrap.innerHTML = `<small style="color:#4338ca">Sık sorulan soru tanımlanmamış.</small>`;
    return;
  }
  wrap.innerHTML = faqs
    .map(
      (f) =>
        `<button class="faq-chip-btn" type="button" data-faq-id="${f.id}">${esc(f.question)}</button>`
    )
    .join("");
}

function startWidgetPolling() {
  if (state.supportPollTimer) clearInterval(state.supportPollTimer);
  state.supportPollTimer = setInterval(() => {
    if (state.widgetConnected && !$("#support-popover").classList.contains("hidden")) {
      syncHelpNestWidget().catch(() => {});
    }
  }, 3500);
}

async function ensureWidgetTicket() {
  if (state.supportTicket) return state.supportTicket;
  const started = await api("/magaza/widget/start", {
    method: "POST",
    json: { customerName: state.user?.ad || "Mağaza Müşterisi" },
  });
  state.supportTicket = started.ticketId;
  sessionStorage.setItem("helpnestStoreTicket", state.supportTicket);
  return state.supportTicket;
}

async function syncHelpNestWidget(extra = {}) {
  if (!state.widgetConnected) return;
  await ensureWidgetTicket();

  let data;
  try {
    data = await api("/magaza/widget/chat", {
      method: "POST",
      json: {
        ticketId: state.supportTicket,
        customerName: state.user?.ad || "Mağaza Müşterisi",
        ...extra,
      },
    });
  } catch (err) {
    // If ticket belongs to a previous store key, start a fresh ticket automatically
    sessionStorage.removeItem("helpnestStoreTicket");
    state.supportTicket = "";
    await ensureWidgetTicket();
    data = await api("/magaza/widget/chat", {
      method: "POST",
      json: {
        ticketId: state.supportTicket,
        customerName: state.user?.ad || "Mağaza Müşterisi",
        ...extra,
      },
    });
  }

  if (extra.message && data.suggestedTool && typeof showTool === "function") {
    $("#widget-tool").value=data.suggestedTool;
    document.querySelector(".widget-tools").open=true;
    await showTool();
  }
  const msgEl = $("#support-messages");
  msgEl.innerHTML = (data.messages || [])
    .map((m) => {
      const cls =
        m.sender === "Müşteri"
          ? "user"
          : m.sender === "Müşteri Temsilcisi"
          ? "agent"
          : m.sender === "Sistem"
          ? "system"
          : "bot";
      return `<div class="chat-bubble ${cls}"><strong>${esc(m.sender)}:</strong> ${esc(m.message)}</div>`;
    })
    .join("");
  msgEl.scrollTop = msgEl.scrollHeight;

  const stLabel = $("#support-state-label");
  if (data.state === "TEMSILCI") {
    stLabel.textContent = "👨‍💼 HelpNest Müşteri Temsilcisi Bağlı";
  } else if (data.state === "COZULDU" || data.state === "KAPATILDI") {
    stLabel.textContent = "✓ Görüşme Tamamlandı";
  } else {
    stLabel.textContent = "🧠 Şirket Politikası Modeli Aktif";
  }

  const closed = data.state === "COZULDU" || data.state === "KAPATILDI";
  $("#support-input").disabled = closed;
  $("#support-send-btn").disabled = closed;
  $("#support-agent-btn").classList.toggle("hidden", data.state !== "AI");
  $("#support-resolved-btn").classList.toggle("hidden", data.state !== "AI");
  $("#support-rate-select").classList.toggle("hidden", data.state === "AI");
  if (data.rating) $("#support-rate-select").value = String(data.rating);
}

/* ================= Event Wiring ================= */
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
      toast("Hesabınız oluşturuldu.");
      saveSession(data);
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
    } catch {}
    clearSession();
  };

  // Widget API Key Connector UI
  $("#widget-key-open-btn").onclick = () => {
    $("#widget-connect-panel").classList.toggle("hidden");
  };
  $("#widget-panel-close-btn").onclick = () => {
    $("#widget-connect-panel").classList.add("hidden");
  };

  $("#form-widget-connect").onsubmit = async (e) => {
    e.preventDefault();
    const key = $("#widget-key-input").value.trim();
    if (!key) return;
    try {
      const res = await api("/magaza/widget-bagla", {
        method: "POST",
        json: { key },
      });
      sessionStorage.removeItem("helpnestStoreTicket");
      state.supportTicket = "";
      applyWidgetConnectionState(res);
      $("#widget-connect-panel").classList.add("hidden");
      toast(`${res.config.storeName} mağazasına özel HelpNest widget'ı başarıyla eklendi!`);
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#widget-disconnect-btn").onclick = async () => {
    try {
      await api("/magaza/widget-bagla", { method: "DELETE" });
      sessionStorage.removeItem("helpnestStoreTicket");
      state.supportTicket = "";
      applyWidgetConnectionState({ connected: false });
      toast("Widget bağlantısı kaldırıldı.");
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Store catalog interactions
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
    btn.textContent = "Görsel analiz ediliyor...";
    try {
      const fd = new FormData();
      fd.append("kalem_id", $("#return-item-select").value);
      fd.append("kullanici_id", String(state.user.id));
      fd.append("foto", file);
      fd.append("aciklama", $("#return-description").value);
      const res = await api("/iade", { method: "POST", body: fd });
      if(res.ticketId) { state.supportTicket=res.ticketId; sessionStorage.setItem("helpnestStoreTicket",res.ticketId); }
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
      btn.textContent = "İade Talebini Gönder";
    }
  };

  // HelpNest Widget Popover Events
  $("#support-fab").onclick = async () => {
    const pop = $("#support-popover");
    pop.classList.toggle("hidden");
    if (!pop.classList.contains("hidden")) {
      // Refresh FAQs in case store owner added new ones on HelpNest
      await checkStoreWidgetStatus();
      await syncHelpNestWidget();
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
    if (!chip) return;
    await syncHelpNestWidget({ faqId: Number(chip.dataset.faqId) });
  };

  $("#support-new-btn").onclick = async () => {
    sessionStorage.removeItem("helpnestStoreTicket");
    state.supportTicket = "";
    await syncHelpNestWidget();
  };

  $("#support-form").onsubmit = async (e) => {
    e.preventDefault();
    const val = $("#support-input").value.trim();
    if (!val) return;
    $("#support-input").value = "";
    await syncHelpNestWidget({ message: val });
  };

  $("#support-agent-btn").onclick = () => syncHelpNestWidget({ requestAgent: true });
  $("#support-resolved-btn").onclick = () => syncHelpNestWidget({ resolved: true });
  $("#support-rate-select").onchange = (e) => {
    if (e.target.value) syncHelpNestWidget({ rating: Number(e.target.value) });
  };
}

async function bootstrap() {
  bindEvents();
  if (state.token) {
    try {
      const user = await api("/me");
      state.user = user;
      await enterApp();
      return;
    } catch {
      clearSession();
    }
  }
}

bootstrap();


