const hnState = {
  token: localStorage.getItem("helpnest_token") || "",
  authMethod: "password",
  matchedAuthorizedName: "",
  user: null,
  store: null,
  authorizedFaces: [],
  pendingAuthorizedFaces: [],
  view: "inbox",
  dashboard: null,
  pollTimer: null,
  activeStream: null,
  replyDrafts: {},
};

const $ = (s) => document.querySelector(s);
const $$ = (s) => Array.from(document.querySelectorAll(s));
const esc = UI.esc;
const toast = UI.toast;

async function hnApi(path, opts = {}) {
  const headers = { ...(opts.headers || {}) };
  if (hnState.token) headers.Authorization = `Bearer ${hnState.token}`;
  if (opts.json !== undefined) {
    headers["Content-Type"] = "application/json";
    opts.body = JSON.stringify(opts.json);
  }
  const res = await fetch(path, { ...opts, headers });
  const ct = res.headers.get("content-type") || "";
  const data = ct.includes("application/json") ? await res.json() : await res.text();
  if (!res.ok) {
    if (res.status === 401 && hnState.token && !path.startsWith("/api/auth/")) clearHnSession();
    throw new Error(typeof data === "object" && data?.detail ? data.detail : "İşlem başarısız.");
  }
  return data;
}

function shortDate(s) {
  if (!s) return "";
  const raw = String(s);
  const d = new Date(raw.includes("T") ? raw : raw.replace(" ", "T"));
  return isNaN(d) ? raw : d.toLocaleString("tr-TR", { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" });
}

/* ================= Camera ================= */
function stopCamera() {
  if (hnState.activeStream) {
    hnState.activeStream.getTracks().forEach((t) => t.stop());
    hnState.activeStream = null;
  }
  ["#login-video", "#train-video", "#reg-video"].forEach((sel) => { const v = $(sel); if (v) { v.srcObject = null; v.classList.add("hidden"); } });
  ["#login-cam-placeholder", "#train-cam-placeholder", "#reg-cam-placeholder"].forEach((s) => $(s)?.classList.remove("hidden"));
  ["#login-face-guide", "#train-face-guide", "#reg-face-guide"].forEach((s) => $(s)?.classList.add("hidden"));
  ["#btn-login-scan-face", "#btn-train-capture", "#btn-reg-add-auth"].forEach((s) => { if ($(s)) $(s).disabled = true; });
}

async function startCamera(videoEl, placeholderEl, guideEl, actionBtn) {
  stopCamera();
  if (!navigator.mediaDevices?.getUserMedia) { toast("Tarayıcınız kamera erişimini desteklemiyor.", true); return false; }
  try {
    const stream = await navigator.mediaDevices.getUserMedia({ video: { width: { ideal: 640 }, height: { ideal: 480 }, facingMode: "user" }, audio: false });
    hnState.activeStream = stream;
    videoEl.srcObject = stream;
    await videoEl.play();
    videoEl.classList.remove("hidden");
    placeholderEl.classList.add("hidden");
    guideEl.classList.remove("hidden");
    if (actionBtn) actionBtn.disabled = false;
    return true;
  } catch (err) {
    toast("Kamera açılamadı: " + (err.message || "İzin verilmedi."), true);
    return false;
  }
}

function captureFrameFromVideo(videoEl) {
  const canvas = $("#capture-canvas");
  canvas.width = videoEl.videoWidth || 480;
  canvas.height = videoEl.videoHeight || 360;
  canvas.getContext("2d").drawImage(videoEl, 0, 0, canvas.width, canvas.height);
  return canvas.toDataURL("image/jpeg", 0.88);
}

async function captureBurst(videoEl, count = 5, delayMs = 150) {
  const frames = [];
  for (let i = 0; i < count; i++) { frames.push(captureFrameFromVideo(videoEl)); await new Promise((r) => setTimeout(r, delayMs)); }
  return frames;
}

function renderWelcomeBanner(name) {
  const clean = (name || "").trim();
  [$("#hn-welcome-banner"), $("#hn-personal-greeting")].forEach((el) => {
    if (!el) return;
    el.textContent = clean ? `Hoş geldin, ${clean}` : "";
    el.classList.toggle("hidden", !clean);
  });
}

/* ================= Session & navigation ================= */
function saveHnSession(payload, matchedName = "") {
  stopCamera();
  hnState.token = payload.token;
  hnState.authMethod = payload.authMethod || "password";
  hnState.matchedAuthorizedName = matchedName || payload.matchedAuthorizedName || "";
  hnState.user = payload.user;
  hnState.store = payload.store;
  localStorage.setItem("helpnest_token", hnState.token);
  enterPlatform();
}

// ---------- Canlı görüşme olayları (SSE) ----------
// /api/inbox/events akışı fetch ile okunur (EventSource Authorization başlığı gönderemez). Bir görüşme değişince
// "hn:ticket-changed" olayı yayılır; görünümler kendini yeniler. Bağlantı yoksa görünümlerin yoklaması sık çalışır.
const hnLive = { ok: false, ctrl: null, retry: null };
function hnLiveStop() {
  hnLive.ok = false;
  clearTimeout(hnLive.retry);
  hnLive.ctrl?.abort();
  hnLive.ctrl = null;
}
async function hnLiveStart() {
  hnLiveStop();
  if (!hnState.token) return;
  const ctrl = new AbortController();
  hnLive.ctrl = ctrl;
  try {
    const res = await fetch("/api/inbox/events", { headers: { Authorization: `Bearer ${hnState.token}`, Accept: "text/event-stream" }, signal: ctrl.signal });
    if (!res.ok || !res.body) throw new Error("sse " + res.status);
    const reader = res.body.pipeThrough(new TextDecoderStream()).getReader();
    let buf = "";
    for (;;) {
      const { value, done } = await reader.read();
      if (done) break;
      buf += value;
      let i;
      while ((i = buf.indexOf("\n\n")) >= 0) {
        const block = buf.slice(0, i); buf = buf.slice(i + 2);
        const ev = (block.match(/^event: ?(.*)$/m) || [])[1] || "message";
        const data = (block.match(/^data: ?(.*)$/m) || [])[1] || "";
        if (ev === "ready") hnLive.ok = true;
        if (ev === "changed") document.dispatchEvent(new CustomEvent("hn:ticket-changed", { detail: { ticketId: data } }));
      }
    }
  } catch (e) { if (ctrl.signal.aborted) return; }
  hnLive.ok = false;
  if (hnLive.ctrl === ctrl && hnState.token) hnLive.retry = setTimeout(hnLiveStart, 3000);
}

function clearHnSession() {
  hnLiveStop();
  stopCamera();
  hnState.token = "";
  hnState.user = null;
  hnState.store = null;
  hnState.matchedAuthorizedName = "";
  localStorage.removeItem("helpnest_token");
  if (hnState.pollTimer) clearInterval(hnState.pollTimer);
  $("#hn-app-shell").classList.add("hidden");
  $("#hn-auth-screen").classList.remove("hidden");
}

function updateTopbar() {
  if (!hnState.user || !hnState.store) return;
  $("#hn-user-name").textContent = hnState.user.fullName;
  $("#hn-user-avatar").textContent = (hnState.user.fullName || "U").trim().charAt(0).toUpperCase();
  $("#hn-store-badge").textContent = hnState.store.storeName;
  $("#hn-auth-method").textContent = "Şifre ile giriş";
  $("#hn-personal-greeting")?.classList.add("hidden");
}

async function enterPlatform() {
  $("#hn-auth-screen").classList.add("hidden");
  $("#hn-app-shell").classList.remove("hidden");
  updateTopbar();
  await refreshSetupState();
  // Politika yüklenmemiş olsa da tüm menüler açılır; eksik adım menüde ve üst şeritte işaretlenir.
  await loadDashboard(true).catch((e) => toast(e.message, true));
  switchView(hnState.view || "inbox");
  if (hnState.pollTimer) clearInterval(hnState.pollTimer);
  hnLiveStart();
  // Canlı bağlantı varken yoklama yalnızca 30 sn'de bir yedek olarak çalışır; yoksa eskisi gibi 4 sn.
  let lastPoll = 0;
  hnState.pollTimer = setInterval(() => {
    if (hnLive.ok && Date.now() - lastPoll < 30000) return;
    lastPoll = Date.now();
    if (hnState.view === "tickets" || hnState.view === "overview") loadDashboard(false).catch(() => {});
    if (hnState.view === "overview" && typeof loadOverview === "function") loadOverview().catch(() => {});
  }, 4000);
}

// Kurulum durumu: politika PDF'i yoksa body.needs-policy (menüde ve Bilgi Bankası kartında yanıp sönen işaret).
async function refreshSetupState() {
  try { hnState.policyReady = (await hnApi("/api/policies/documents")).chunkCount > 0; }
  catch { hnState.policyReady = false; }
  document.body.classList.toggle("needs-policy", !hnState.policyReady);
  return hnState.policyReady;
}

function switchView(viewName) {
  if (!document.getElementById(`hn-view-${viewName}`)) viewName = "inbox";
  // Müşteri görüşmeleri ve iade kararları mağazanın kendi yönetim panelinde yürütülür.
  if (viewName === "tickets" || viewName === "returns") {
    window.location.href = "http://localhost:8000/magaza-yonetim";
    return;
  }
  if (viewName !== "face") stopCamera();
  hnState.view = viewName;
  document.body.dataset.view = viewName;
  $$(".hn-view").forEach((v) => v.classList.add("hidden"));
  $(`#hn-view-${viewName}`).classList.remove("hidden");
  $$(".hn-nav-btn").forEach((b) => b.classList.toggle("active", b.dataset.view === viewName));
  $("#sidebar").classList.remove("open");
  window.scrollTo({ top: 0 });
  if (viewName === "face") loadAuthorizedFaces().catch(() => renderAuthorizedFacesList());
  if (viewName === "widget" && typeof loadCommerceAdmin === "function") loadCommerceAdmin().catch((e) => toast(e.message, true));
  if (viewName === "returns" && typeof loadReturnReviews === "function") loadReturnReviews().catch((e) => toast(e.message, true));
  if (viewName === "overview" && typeof loadOverview === "function") loadOverview().catch(() => {});
  if (viewName === "lab" && typeof loadLab === "function") loadLab().catch((e) => toast(e.message, true));
  if (viewName === "policies" && typeof loadProposals === "function") loadProposals().catch(() => {});
  if (typeof panelOnView === "function") panelOnView(viewName);
}

/* ================= Registration: pending faces ================= */
function renderPendingRegAuthorizedFaces() {
  const box = $("#hn-reg-authorized-list");
  if (!box) return;
  if (!hnState.pendingAuthorizedFaces.length) { box.innerHTML = `<p class="tiny muted">Henüz yetkili eklenmedi.</p>`; return; }
  box.innerHTML = hnState.pendingAuthorizedFaces.map((item, idx) => `
    <div class="row-between faq">
      <div><strong>${esc(item.authorizedName)}</strong> ${item.roleTitle ? `<span class="badge">${esc(item.roleTitle)}</span>` : ""}<div class="tiny muted">${item.frames.length} kare hazır</div></div>
      <button class="btn btn-danger btn-xs" type="button" data-remove-pending-auth="${idx}">Kaldır</button>
    </div>`).join("");
}

/* ================= Dashboard ================= */
async function loadDashboard(renderPoliciesToo = false) {
  $$("[data-reply-input]").forEach((inp) => { hnState.replyDrafts[inp.dataset.replyInput] = inp.value; });
  const focused = document.activeElement?.dataset?.replyInput;

  const data = await hnApi("/api/dashboard");
  hnState.dashboard = data;
  hnState.store = data.store;
  if (Array.isArray(data.authorizedFaces)) hnState.authorizedFaces = data.authorizedFaces;
  updateTopbar();

  const q = data.stats.activeQueue || 0;
  const badge = $("#hn-queue-badge");
  if (badge) { badge.textContent = String(q); badge.classList.toggle("hot", q > 0); }
  if ($("#active-queue-count-label")) $("#active-queue-count-label").textContent = `${q} bekleyen`;

  renderKpis(data.stats);
  renderTickets(data.tickets);
  renderWidgetSection(data.store, data.faqs);
  renderPdfKnowledgeSummary(data.store, data.policyDocuments || []);
  if (renderPoliciesToo || !$("#hn-policies-inputs").children.length) renderPoliciesForm(data.policies);
  renderModelSummary(data.store);
  if (hnState.view === "face") renderAuthorizedFacesList();
  if (focused) { const el = $(`[data-reply-input="${focused}"]`); if (el) { el.focus(); el.setSelectionRange(el.value.length, el.value.length); } }
}

function renderKpis(stats) {
  const total = stats.totalTickets || 0;
  const aiRate = total ? stats.aiResolved / total : 0;
  const sat = stats.satisfactionPercent == null ? "–" : `%${stats.satisfactionPercent}`;
  const card = (ic, label, value, foot) => `
    <div class="card kpi">
      <div class="kpi-top"><span class="stat-label">${label}</span></div>
      <div class="stat-value">${value}</div>
      <div class="stat-foot">${foot}</div>
    </div>`;
  $("#hn-kpi-grid").innerHTML =
    card("", "Toplam görüşme", total, "Müşterinin yazdığı konuşmalar") +
    card("", "NestAI ile çözüldü", stats.aiResolved, `Müşteri onaylı · tüm görüşmelerin ${UI.pct(aiRate)}`) +
    card("", "Temsilciye aktarıldı", stats.escalated, `${stats.activeQueue || 0} görüşme temsilcide`) +
    card("", "Olumlu değerlendirme", sat, stats.ratingCount ? `${stats.ratingCount} puanın 4 veya 5 olanları` : "Henüz puan yok");
}

function messagesHtml(messages) {
  return messages.map((m) => {
    const cls = m.sender === "Müşteri" ? "user" : m.sender === "Müşteri Temsilcisi" ? "agent" : m.sender === "Sistem" ? "system" : "bot";
    const who = cls === "system" ? "" : `<span class="who">${esc(["HelpNest AI", "Politika Modeli"].includes(m.sender) ? "NestAI" : m.sender)}</span>`;
    return `<div class="msg ${cls}">${who}${esc(m.message)}</div>`;
  }).join("");
}

function renderTickets(tickets) {
  if (!$("#hn-active-tickets")) return;
  const active = tickets.filter((t) => t.state === "TEMSILCI");
  const history = tickets.filter((t) => t.state !== "TEMSILCI");

  const activeEl = $("#hn-active-tickets");
  if (!active.length) {
    activeEl.innerHTML = `<div class="empty">Bekleyen talep yok. Asistanın çözemediği konuşmalar anında burada görünür.</div>`;
  } else {
    activeEl.innerHTML = active.map((t) => `
      <article class="ticket">
        <div class="ticket-head">
          <div class="row"><span class="avatar">${esc((t.customerName || "M").charAt(0).toUpperCase())}</span>
            <div><strong>${esc(t.customerName)}</strong><div class="tiny muted">#${esc(t.id.slice(0, 7))} · ${esc(shortDate(t.updatedAt))}</div></div></div>
          <button class="btn btn-sm" type="button" data-close-ticket="${esc(t.id)}">Çözüldü olarak kapat</button>
        </div>
        ${t.escalationReason ? `<div class="note warn ticket-reason"><strong>Neden aktarıldı:</strong> ${esc(t.escalationReason)}</div>` : ""}
        ${t.contextSummary ? `<details class="ticket-context"><summary class="small strong" style="cursor:pointer">Müşteri bağlamı</summary><div class="mt-1">${esc(t.contextSummary)}</div></details>` : ""}
        <div class="chat-log">${messagesHtml(t.messages)}</div>
        <div class="ticket-reply">
          <input type="text" placeholder="Müşteriye yanıt yazın…" value="${esc(hnState.replyDrafts[t.id] || "")}" data-reply-input="${esc(t.id)}" />
          <button class="btn btn-primary" type="button" data-reply-btn="${esc(t.id)}">Gönder</button>
        </div>
      </article>`).join("");
    activeEl.querySelectorAll(".chat-log").forEach((el) => { el.scrollTop = el.scrollHeight; });
  }

  const histEl = $("#hn-history-tickets");
  if (!history.length) { histEl.innerHTML = `<div class="empty">Henüz geçmiş görüşme yok.</div>`; return; }
  const open = new Set($$("#hn-history-tickets details[open]").map((d) => d.dataset.id));
  histEl.innerHTML = history.slice(0, 15).map((t) => {
    const state = { COZULDU: ["badge-green", "NestAI çözdü"], KAPATILDI: ["badge-blue", "Temsilci kapattı"], AI: ["", "NestAI"] }[t.state] || ["", t.state];
    const last = t.messages.filter((m) => m.sender === "Müşteri").slice(-1)[0];
    return `
    <div class="history-ticket">
      <details data-id="${esc(t.id)}" ${open.has(t.id) ? "open" : ""}>
        <summary>
          <div class="row-between"><strong class="small">${esc(t.customerName)}</strong><span class="badge ${state[0]}">${state[1]}</span></div>
          <div class="tiny muted ellipsis mt-1">${last ? esc(last.message) : "Mesaj yok"}</div>
          <div class="tiny muted">${esc(shortDate(t.updatedAt))}${t.rating ? ` · puan ${t.rating}/5` : ""}</div>
        </summary>
        <div class="chat-log">${messagesHtml(t.messages)}</div>
      </details>
    </div>`;
  }).join("");
}

function renderWidgetSection(store, faqs) {
  $("#widget-store-name-label").textContent = store.storeName;
  if ($("#hn-helpnest-url")) $("#hn-helpnest-url").textContent = `${location.protocol}//${location.host}`;
  const pending = !store.widgetKey || store.widgetKey.startsWith("PENDING");
  $("#hn-widget-key").textContent = pending ? "Henüz açılmadı" : store.widgetKey;
  $("#hn-embed-script").textContent = pending ? "Politika PDF'i yüklendikten sonra burada görünür."
    : `<script src="${location.protocol}//${location.host}/widget.js?key=${store.widgetKey}"></script>`;
  $("#btn-copy-key").disabled = pending; $("#btn-regen-key").disabled = pending;
  const list = $("#hn-faq-list");
  if (!faqs.length) { list.innerHTML = `<p class="small muted">Henüz soru eklenmedi.</p>`; return; }
  list.innerHTML = faqs.map((f) => `
    <div class="faq">
      <div class="row-between"><strong class="small">${esc(f.question)}</strong><button class="btn btn-ghost btn-xs" type="button" data-del-faq="${f.id}">Sil</button></div>
      <div class="small text-2 mt-1">${esc(f.answer)}</div>
    </div>`).join("");
}

function renderPdfKnowledgeSummary(store, docs) {
  const el = $("#hn-pdf-kb-summary");
  if (!el) return;
  const chunks = store?.pdfChunkCount ?? 0;
  if (!docs.length) { el.innerHTML = `<div class="empty">Henüz belge yok. ${chunks} metin parçası indekste.</div>`; return; }
  el.innerHTML = `
    <div class="row-between small"><span class="muted">${docs.length} belge</span><span class="badge badge-blue">${chunks} indeks parçası</span></div>
    <div class="mt-1">${docs.map((d) => `
      <div class="doc">
        <span class="doc-ic">PDF</span>
        <div style="min-width:0"><strong class="small ellipsis">${esc(d.fileName)}</strong><div class="tiny muted">${d.pageCount} sayfa · ${d.chunkCount} parça · ${Number(d.charCount).toLocaleString("tr-TR")} karakter</div></div>
        <span class="tiny muted">${esc(shortDate(d.uploadedAt))}</span>
      </div>`).join("")}</div>`;
}

function renderPoliciesForm(policies) {
  if (!policies.length) {
    $("#hn-policies-inputs").innerHTML = `<div class="empty">Henüz politika bölümü çıkarılmadı. PDF yükleyerek başlayın.</div>`;
    return;
  }
  const hints = {
    iade: "İade süresi, hasarlı ürün prosedürü, geri ödeme",
    iptal: "Hangi aşamaya kadar iptal edilebilir",
    kargo_muafiyeti: "Kargo ücreti ve ücretsiz kargo limiti",
    kampanyalar: "İndirim ve promosyon koşulları",
    adres_degisikligi: "Kargo öncesi/sonrası adres değişikliği",
  };
  $("#hn-policies-inputs").innerHTML = policies.map((p) => `
    <div class="field policy-field">
      <label>${esc(p.title)} <span class="hint">· ${esc(hints[p.key] || p.key)}</span></label>
      <textarea rows="3" data-policy-key="${esc(p.key)}" data-policy-title="${esc(p.title)}" required>${esc(p.policyText)}</textarea>
    </div>`).join("");
}

function renderModelSummary(store, extra = null) {
  const chunks = store.pdfChunkCount ?? 0;
  const acc = extra?.trainAccuracy ?? store.modelAccuracy ?? 0;
  $("#model-badge-summary").textContent = `Politika sınıflandırıcısı · ${chunks} bilgi parçası`;
  const metric = (label, value) => `<div class="metric"><span>${label}</span><strong>${value}</strong></div>`;
  $("#hn-train-metrics").innerHTML = `
    <div class="metric-grid">
      ${metric("Eğitim doğruluğu", `%${acc}`)}
      ${metric("Eğitim örneği", extra?.sampleCount ?? store.modelSamples ?? "–")}
      ${metric("Bilgi tabanı", `${chunks} parça`)}
      ${extra ? metric("Dağarcık", `${extra.vocabularySize} terim`) : ""}
      ${extra ? metric("Epoch / kayıp", `${extra.epochs} / ${extra.finalLoss}`) : ""}
      ${extra ? metric("Süre", `${extra.durationMs} ms`) : ""}
    </div>
    <p class="tiny muted mt-2">Son eğitim: ${esc(shortDate(extra?.trainedAt || store.modelTrainedAt) || "–")} · Mimari: karakter n-gram + kelime TF-IDF → L2 düzenlemeli softmax, açık küme için sınıf merkezine kosinüs kontrolü.</p>
    <p class="tiny muted">Bu sınıflandırıcı NestLM değildir. Eğitim doğruluğu yalnızca eğitim örneklerindeki uyumu gösterir; canlı sohbet başarısı genel bakıştaki müşteri onayları ve puanlarla izlenir.</p>`;
}

/* ================= Authorized faces ================= */
async function loadAuthorizedFaces() {
  const res = await hnApi("/api/face/authorized");
  hnState.authorizedFaces = Array.isArray(res.items) ? res.items : [];
  updateTopbar();
  renderAuthorizedFacesList();
}

function renderAuthorizedFacesList() {
  const list = hnState.authorizedFaces || [];
  $("#face-train-report").textContent = list.length
    ? "Yüz tanımayla giriş yapan kişi, eşleşen yetkilinin adıyla karşılanır."
    : "Henüz yetkili yok. Soldan ad girip kamerayla kayıt ekleyin.";
  const container = $("#hn-authorized-faces-list");
  if (!container) return;
  container.innerHTML = list.length ? list.map((item) => `
    <div class="row-between faq">
      <div class="row"><span class="avatar">${esc(item.authorizedName.charAt(0).toUpperCase())}</span>
        <div><strong>${esc(item.authorizedName)}</strong> ${item.roleTitle ? `<span class="badge badge-violet">${esc(item.roleTitle)}</span>` : ""}<div class="tiny muted">${esc(item.samples || 5)} kare · ${esc(shortDate(item.createdAt))}</div></div></div>
      <button class="btn btn-ghost btn-xs" type="button" data-del-auth-face="${item.id}">Sil</button>
    </div>`).join("") : "";
}

async function submitAuthorizedFaceEnrollment(authorizedName, roleTitle, frames) {
  $("#captured-thumbs-grid").innerHTML = frames.slice(0, 12).map((src) => `<img src="${src}" alt="Yüz karesi" />`).join("");
  $("#face-train-report").textContent = "Yüz vektörleri çıkarılıyor…";
  const res = await hnApi("/api/face/train", { method: "POST", json: { authorizedName, roleTitle, frames } });
  hnState.user.faceTrained = true;
  await loadAuthorizedFaces();
  toast(`${authorizedName} kaydedildi.`);
  return res;
}

async function runLiveFaceLogin(frames) {
  const statusEl = $("#face-login-status");
  statusEl.className = "status-note";
  statusEl.textContent = "Yüz kayıtlı yetkililerle karşılaştırılıyor…";
  statusEl.classList.remove("hidden");
  try {
    const res = await hnApi("/api/auth/face-login", { method: "POST", json: { username: $("#hn-face-user").value.trim(), frames } });
    const name = res.authorizedName || res.session?.user?.fullName || "";
    statusEl.className = "status-note ok";
    statusEl.textContent = `${name ? name + ", hoş geldin" : "Hoş geldin"} (benzerlik %${Math.round((res.confidence || 0) * 100)}).`;
    saveHnSession(res.session, name);
  } catch (err) {
    statusEl.className = "status-note error";
    statusEl.textContent = err.message;
  }
}

/* ================= Events ================= */
function bindEvents() {
  $$(".hn-auth-tab").forEach((tab) => {
    tab.onclick = () => {
      $$(".hn-auth-tab").forEach((t) => t.classList.remove("active"));
      tab.classList.add("active");
      const m = tab.dataset.tab;
      $("#hn-form-login").classList.toggle("hidden", m !== "login");
      $("#hn-form-register").classList.toggle("hidden", m !== "register");
    };
  });

  $("#hn-form-login").onsubmit = async (e) => {
    e.preventDefault();
    try {
      const payload = await hnApi("/api/auth/login", { method: "POST", json: { username: $("#hn-login-user").value.trim(), password: $("#hn-login-pass").value } });
      saveHnSession(payload, "");
    } catch (err) { toast(err.message, true); }
  };

  $("#hn-form-register").onsubmit = async (e) => {
    e.preventDefault();
    const submitBtn = $("#hn-form-register button[type='submit']");
    const prev = submitBtn.textContent;
    submitBtn.disabled = true;
    submitBtn.textContent = "Mağaza oluşturuluyor…";
    try {
      const fd = new FormData();
      fd.append("fullName", $("#hn-reg-name").value.trim());
      fd.append("storeName", $("#hn-reg-store").value.trim());
      fd.append("username", $("#hn-reg-user").value.trim());
      fd.append("password", $("#hn-reg-pass").value);
      const payload = await hnApi("/api/auth/register", { method: "POST", body: fd });
      e.target.reset();
      toast("Mağazanız oluşturuldu. Kurulumu tamamlamak için politika PDF'inizi yükleyin.");
      hnState.view = "inbox";
      saveHnSession(payload, "");
    } catch (err) { toast(err.message, true); }
    finally { submitBtn.disabled = false; submitBtn.textContent = prev; }
  };

  $$(".hn-nav-btn").forEach((btn) => { btn.onclick = () => switchView(btn.dataset.view); });
  $("#menu-btn").onclick = () => $("#sidebar").classList.toggle("open");
  document.addEventListener("click", (e) => { const go = e.target.closest("[data-go]"); if (go) switchView(go.dataset.go); });

  $("#hn-logout-btn").onclick = async () => { try { await hnApi("/api/auth/logout", { method: "POST" }); } catch {} clearHnSession(); };

  if ($("#hn-active-tickets")) $("#hn-active-tickets").onclick = async (e) => {
    const closeBtn = e.target.closest("[data-close-ticket]");
    if (closeBtn) {
      try {
        await hnApi(`/api/tickets/${encodeURIComponent(closeBtn.dataset.closeTicket)}/close`, { method: "POST" });
        delete hnState.replyDrafts[closeBtn.dataset.closeTicket];
        toast("Görüşme kapatıldı.");
        await loadDashboard(false);
      } catch (err) { toast(err.message, true); }
      return;
    }
    const replyBtn = e.target.closest("[data-reply-btn]");
    if (replyBtn) {
      const tid = replyBtn.dataset.replyBtn;
      const inp = $(`[data-reply-input="${tid}"]`);
      const text = inp?.value.trim() || "";
      if (!text) return;
      try {
        await hnApi(`/api/tickets/${encodeURIComponent(tid)}/reply`, { method: "POST", json: { message: text } });
        hnState.replyDrafts[tid] = "";
        inp.value = "";
        await loadDashboard(false);
      } catch (err) { toast(err.message, true); }
    }
  };
  if ($("#hn-active-tickets")) $("#hn-active-tickets").onkeydown = (e) => {
    if (e.key === "Enter" && e.target.matches("[data-reply-input]")) { e.preventDefault(); $(`[data-reply-btn="${e.target.dataset.replyInput}"]`)?.click(); }
  };

  if ($("#btn-copy-url")) $("#btn-copy-url").onclick = async () => {
    const url = $("#hn-helpnest-url").textContent.trim();
    try { await navigator.clipboard.writeText(url); toast("HelpNest adresi kopyalandı."); } catch { toast(`Adres: ${url}`); }
  };
  $("#btn-copy-key").onclick = async () => {
    const key = $("#hn-widget-key").textContent.trim();
    try { await navigator.clipboard.writeText(key); toast("Anahtar kopyalandı."); } catch { toast(`Anahtar: ${key}`); }
  };
  $("#btn-regen-key").onclick = async () => {
    const ok = await UI.confirm({ title: "Widget anahtarı yenilensin mi?", bodyHtml: "Eski anahtarla gömülmüş widget'lar çalışmayı bırakır.", confirmText: "Yenile", danger: true });
    if (!ok) return;
    try {
      const res = await hnApi("/api/store/regenerate-key", { method: "POST" });
      hnState.store.widgetKey = res.widgetKey;
      renderWidgetSection(hnState.store, hnState.dashboard?.faqs || []);
      toast("Yeni anahtar üretildi.");
    } catch (err) { toast(err.message, true); }
  };

  $("#hn-form-faq").onsubmit = async (e) => {
    e.preventDefault();
    try {
      await hnApi("/api/faqs", { method: "POST", json: { question: $("#faq-q").value.trim(), answer: $("#faq-a").value.trim() } });
      e.target.reset();
      toast("Soru eklendi; model güncellendi.");
      await loadDashboard(false);
    } catch (err) { toast(err.message, true); }
  };
  $("#hn-faq-list").onclick = async (e) => {
    const btn = e.target.closest("[data-del-faq]");
    if (!btn) return;
    try { await hnApi(`/api/faqs/${btn.dataset.delFaq}`, { method: "DELETE" }); await loadDashboard(false); }
    catch (err) { toast(err.message, true); }
  };

  $("#hn-form-policies").onsubmit = async (e) => {
    e.preventDefault();
    const btn = $("#btn-save-train-policies");
    btn.disabled = true;
    btn.textContent = "Sınıflandırıcı güncelleniyor…";
    try {
      const policies = $$("[data-policy-key]").map((el) => ({ key: el.dataset.policyKey, title: el.dataset.policyTitle, policyText: el.value.trim() }));
      const res = await hnApi("/api/policies/save", { method: "POST", json: { policies } });
      await loadDashboard(true);
      renderModelSummary(hnState.store, res);
      toast(`Politika sınıflandırıcısı ${res.durationMs} ms'de güncellendi.`);
    } catch (err) { toast(err.message, true); }
    finally { btn.disabled = false; btn.textContent = "Kaydet ve sınıflandırıcıyı güncelle"; }
  };
  $("#btn-retrain-only").onclick = async () => {
    try {
      const res = await hnApi("/api/model/train", { method: "POST" });
      await loadDashboard(false);
      renderModelSummary(hnState.store, res);
      toast(`Politika sınıflandırıcısı güncellendi (${res.durationMs} ms).`);
    } catch (err) { toast(err.message, true); }
  };
}

async function bootstrap() {
  bindEvents();
  if (hnState.token) {
    try { saveHnSession(await hnApi("/api/auth/me"), ""); }
    catch { clearHnSession(); }
  }
}

bootstrap();

document.addEventListener("hn:ticket-changed", () => {
  if (hnState.view === "tickets" || hnState.view === "overview") loadDashboard(false).catch(() => {});
});
