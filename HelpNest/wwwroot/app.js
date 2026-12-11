const hnState = {
  token: localStorage.getItem("helpnest_token") || "",
  authMethod: "password",
  matchedAuthorizedName: "",
  user: null,
  store: null,
  authorizedFaces: [],
  pendingAuthorizedFaces: [],
  view: "tickets",
  dashboard: null,
  pollTimer: null,
  activeStream: null,
  replyDrafts: {},
};

const $ = (s) => document.querySelector(s);
const $$ = (s) => Array.from(document.querySelectorAll(s));

function esc(v) {
  return String(v ?? "").replace(/[&<>"']/g, (c) => ({
    "&": "&amp;",
    "<": "&lt;",
    ">": "&gt;",
    '"': "&quot;",
    "'": "&#39;",
  })[c]);
}

function toast(msg, isError = false) {
  const el = document.createElement("div");
  el.className = `toast${isError ? " error" : ""}`;
  el.textContent = msg;
  $("#toast-box").appendChild(el);
  setTimeout(() => el.remove(), 4000);
}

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
    if (res.status === 401 && hnState.token && !path.startsWith("/api/auth/")) {
      clearHnSession();
    }
    throw new Error(typeof data === "object" && data?.detail ? data.detail : "İşlem başarısız.");
  }
  return data;
}

/* ================= Camera Helpers ================= */
function stopCamera() {
  if (hnState.activeStream) {
    hnState.activeStream.getTracks().forEach((t) => t.stop());
    hnState.activeStream = null;
  }
  ["#login-video", "#train-video", "#reg-video"].forEach((sel) => {
    const v = $(sel);
    if (v) {
      v.srcObject = null;
      v.classList.add("hidden");
    }
  });
  $("#login-cam-placeholder")?.classList.remove("hidden");
  $("#train-cam-placeholder")?.classList.remove("hidden");
  $("#reg-cam-placeholder")?.classList.remove("hidden");
  $("#login-face-guide")?.classList.add("hidden");
  $("#train-face-guide")?.classList.add("hidden");
  $("#reg-face-guide")?.classList.add("hidden");
  if ($("#btn-login-scan-face")) $("#btn-login-scan-face").disabled = true;
  if ($("#btn-train-capture")) $("#btn-train-capture").disabled = true;
  if ($("#btn-reg-add-auth")) $("#btn-reg-add-auth").disabled = true;
}

async function startCamera(videoEl, placeholderEl, guideEl, actionBtn) {
  stopCamera();
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
    toast("Tarayıcınız canlı kamera erişimini desteklemiyor.", true);
    return false;
  }
  try {
    const stream = await navigator.mediaDevices.getUserMedia({
      video: { width: { ideal: 640 }, height: { ideal: 480 }, facingMode: "user" },
      audio: false,
    });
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
  const w = videoEl.videoWidth || 480;
  const h = videoEl.videoHeight || 360;
  canvas.width = w;
  canvas.height = h;
  const ctx = canvas.getContext("2d");
  ctx.drawImage(videoEl, 0, 0, w, h);
  return canvas.toDataURL("image/jpeg", 0.88);
}

async function captureBurst(videoEl, count = 5, delayMs = 150) {
  const frames = [];
  for (let i = 0; i < count; i++) {
    frames.push(captureFrameFromVideo(videoEl));
    await new Promise((r) => setTimeout(r, delayMs));
  }
  return frames;
}

function renderWelcomeBanner(name) {
  const cleanName = (name || "").trim();
  const authEl = $("#hn-welcome-banner");
  const dashEl = $("#hn-personal-greeting");
  if (!cleanName) {
    authEl?.classList.add("hidden");
    dashEl?.classList.add("hidden");
    return;
  }
  const msg = `${cleanName}, Hoş Geldin`;
  if (authEl) {
    authEl.textContent = `👋 ${msg}`;
    authEl.classList.remove("hidden");
  }
  if (dashEl) {
    dashEl.textContent = `👋 ${msg}`;
    dashEl.classList.remove("hidden");
  }
}

/* ================= Session & Navigation ================= */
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

function clearHnSession() {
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
  const displayName = hnState.matchedAuthorizedName || hnState.user.fullName;
  $("#hn-user-name").textContent = displayName;
  $("#hn-store-badge").textContent = hnState.store.storeName;
  $("#hn-auth-method").textContent =
    hnState.authMethod === "face_model" ? "📷 Canlı Yüz Tanıma ile Giriş" : "🔑 Şifre ile Giriş";

  if (hnState.authMethod === "face_model" && hnState.matchedAuthorizedName) {
    renderWelcomeBanner(hnState.matchedAuthorizedName);
  } else {
    $("#hn-personal-greeting")?.classList.add("hidden");
  }

  const pill = $("#face-status-pill");
  const count = hnState.authorizedFaces.length;
  if (count > 0) {
    pill.textContent = `${count} Yetkili Yüz Kayıtlı`;
    pill.className = "badge badge-emerald";
  } else if (hnState.user.faceTrained) {
    pill.textContent = `1 Yetkili Kayıtlı (${hnState.user.faceSamples} Kare)`;
    pill.className = "badge badge-emerald";
  } else {
    pill.textContent = "Yetkili Kaydı Yok";
    pill.className = "badge badge-slate";
  }
}

async function enterPlatform() {
  $("#hn-auth-screen").classList.add("hidden");
  $("#hn-app-shell").classList.remove("hidden");
  updateTopbar();
  await loadDashboard(true);
  switchView(hnState.view || "tickets");

  if (hnState.pollTimer) clearInterval(hnState.pollTimer);
  hnState.pollTimer = setInterval(() => {
    if (hnState.view === "tickets") {
      loadDashboard(false).catch(() => {});
    }
  }, 3500);
}

function switchView(viewName) {
  if (viewName !== "face") stopCamera();
  hnState.view = viewName;
  $$(".hn-view").forEach((v) => v.classList.add("hidden"));
  $(`#hn-view-${viewName}`).classList.remove("hidden");
  $$(".hn-nav-btn").forEach((b) => b.classList.toggle("active", b.dataset.view === viewName));
  if (viewName === "face") loadAuthorizedFaces().catch(() => renderAuthorizedFacesList());
  if (viewName === "policies" && typeof loadCommerceAdmin === "function") {
    loadCommerceAdmin().catch(() => {});
  }
}

/* ================= Pending Registration Authorized Faces ================= */
function renderPendingRegAuthorizedFaces() {
  const box = $("#hn-reg-authorized-list");
  if (!box) return;
  if (!hnState.pendingAuthorizedFaces.length) {
    box.innerHTML = `<div class="empty-box">Henüz yetkili yüzü eklenmedi (isteğe bağlıdır).</div>`;
    return;
  }
  box.innerHTML = hnState.pendingAuthorizedFaces
    .map(
      (item, idx) => `
    <div class="faq-item">
      <div class="faq-item-head">
        <div>
          <strong>👤 ${esc(item.authorizedName)}</strong>
          ${item.roleTitle ? `<small style="color:var(--ink-muted);margin-left:6px">(${esc(item.roleTitle)})</small>` : ""}
          <div style="font-size:0.78rem;color:var(--ink-muted)">${item.frames.length} canlı kamera karesi hazır</div>
        </div>
        <button class="btn btn-danger btn-xs" type="button" data-remove-pending-auth="${idx}">Kaldır</button>
      </div>
    </div>`
    )
    .join("");
}

/* ================= Dashboard Rendering ================= */
async function loadDashboard(renderPoliciesToo = false) {
  $$("[data-reply-input]").forEach((inp) => {
    hnState.replyDrafts[inp.dataset.replyInput] = inp.value;
  });

  const data = await hnApi("/api/dashboard");
  hnState.dashboard = data;
  hnState.store = data.store;
  if (Array.isArray(data.authorizedFaces)) {
    hnState.authorizedFaces = data.authorizedFaces;
  }
  updateTopbar();

  $("#hn-queue-badge").textContent = String(data.stats.activeQueue || 0);
  $("#active-queue-count-label").textContent = `${data.stats.activeQueue || 0} bekleyen`;

  renderKpis(data.stats);
  renderTickets(data.tickets);
  renderWidgetSection(data.store, data.faqs);
  renderPdfKnowledgeSummary(data.store, data.policyDocuments || []);
  if (renderPoliciesToo || !$("#hn-policies-inputs").children.length) {
    renderPoliciesForm(data.policies);
  }
  renderModelSummary(data.store);
  if (hnState.view === "face") renderAuthorizedFacesList();
}

function renderKpis(stats) {
  const sat = stats.avgRating ? `${stats.avgRating} / 5 (${stats.ratingCount} oy)` : "-";
  $("#hn-kpi-grid").innerHTML = `
    <div class="kpi-card"><span>Toplam Mağaza Görüşmesi</span><strong>${stats.totalTickets}</strong></div>
    <div class="kpi-card"><span>Politika Modeli Çözümü</span><strong>${stats.aiResolved}</strong></div>
    <div class="kpi-card"><span>Temsilciye Yönlendirilen</span><strong>${stats.escalated}</strong></div>
    <div class="kpi-card"><span>Müşteri Memnuniyeti</span><strong>${esc(sat)}</strong></div>
  `;
}

function renderTickets(tickets) {
  const active = tickets.filter((t) => t.state === "TEMSILCI");
  const history = tickets.filter((t) => t.state !== "TEMSILCI");

  const activeEl = $("#hn-active-tickets");
  if (!active.length) {
    activeEl.innerHTML = `<div class="empty-box">Şu an müşteri temsilcisi bekleyen açık talep yok. Politika modelinin çözemediği sorular anında buraya düşer.</div>`;
  } else {
    activeEl.innerHTML = active
      .map((t) => {
        const draft = hnState.replyDrafts[t.id] || "";
        return `
        <div class="ticket-card active-ticket">
          <div class="card-head-row">
            <div>
              <strong>👤 ${esc(t.customerName)}</strong>
              <small style="color:var(--ink-muted);margin-left:6px">#${esc(t.id.slice(0, 7))} · ${esc(t.updatedAt)}</small>
            </div>
            <button class="btn btn-danger btn-xs" type="button" data-close-ticket="${esc(t.id)}">Çözüldü &amp; Kapat</button>
          </div>
          ${t.escalationReason ? `<div class="ticket-reason">⚠️ Otomatik Yönlendirme Nedeni: ${esc(t.escalationReason)}</div>` : ""}
          ${t.contextSummary ? `<div class="metrics-box" style="margin-bottom:8px;font-size:0.8rem"><strong>📋 Aktarılan Müşteri &amp; Süreç Bağlamı:</strong><br/>${esc(t.contextSummary)}</div>` : ""}
          <div class="ticket-messages">
            ${t.messages
              .map((m) => {
                const cls =
                  m.sender === "Müşteri" ? "customer" : m.sender === "Müşteri Temsilcisi" ? "agent" : m.sender === "Sistem" ? "system" : "";
                return `<div class="t-msg ${cls}"><strong>${esc(m.sender)}:</strong> ${esc(m.message)}</div>`;
              })
              .join("")}
          </div>
          <div style="display:flex;gap:8px">
            <input type="text" placeholder="Müşteriye canlı yanıt yazın..." value="${esc(draft)}" data-reply-input="${esc(t.id)}" style="flex:1" />
            <button class="btn btn-indigo btn-sm" type="button" data-reply-btn="${esc(t.id)}">Yanıt Gönder</button>
          </div>
        </div>`;
      })
      .join("");
  }

  const histEl = $("#hn-history-tickets");
  if (!history.length) {
    histEl.innerHTML = `<div class="empty-box">Henüz geçmiş veya model tarafından kapatılmış görüşme yok.</div>`;
  } else {
    histEl.innerHTML = history
      .slice(0, 15)
      .map(
        (t) => `
      <div class="ticket-card">
        <div class="card-head-row">
          <strong>${esc(t.customerName)} · #${esc(t.id.slice(0, 6))}</strong>
          <span class="badge ${t.state === "COZULDU" ? "badge-emerald" : "badge-slate"}">${esc(t.state)}</span>
        </div>
        <div style="font-size:0.78rem;color:var(--ink-muted)">
          ${esc(t.updatedAt)} ${t.rating ? `· ⭐ Puan: ${t.rating}/5` : ""}
        </div>
        <div class="ticket-messages" style="max-height:140px">
          ${t.messages.map((m) => `<div class="t-msg"><strong>${esc(m.sender)}:</strong> ${esc(m.message)}</div>`).join("")}
        </div>
      </div>`
      )
      .join("");
  }
}

function renderWidgetSection(store, faqs) {
  $("#widget-store-name-label").textContent = store.storeName;
  $("#hn-widget-key").textContent = store.widgetKey;
  const host = `${location.protocol}//${location.host}`;
  $("#hn-embed-script").textContent = `<script src="${host}/widget.js?key=${store.widgetKey}"></script>`;

  const list = $("#hn-faq-list");
  if (!faqs.length) {
    list.innerHTML = `<div class="empty-box">Henüz sık sorulan soru eklenmemiş.</div>`;
    return;
  }
  list.innerHTML = faqs
    .map(
      (f) => `
    <div class="faq-item">
      <div class="faq-item-head">
        <strong>❓ ${esc(f.question)}</strong>
        <button class="btn btn-danger btn-xs" type="button" data-del-faq="${f.id}">Sil</button>
      </div>
      <div style="font-size:0.86rem;color:var(--ink-muted);margin-top:5px">${esc(f.answer)}</div>
    </div>`
    )
    .join("");
}

function renderPdfKnowledgeSummary(store, docs) {
  const el = $("#hn-pdf-kb-summary");
  if (!el) return;
  const chunks = store?.pdfChunkCount ?? 0;
  if (!docs.length) {
    el.innerHTML = `<div><strong>📚 Vektör Bilgi Tabanı:</strong> ${chunks} aktif metin parçası (chunk). Henüz yüklenmiş PDF kaydı yok.</div>`;
    return;
  }
  el.innerHTML = `
    <div><strong>📚 Aktif PDF Vektör Bilgi Tabanı:</strong> ${docs.length} PDF belgesi · Toplam <strong>${chunks}</strong> parçalanmış (chunk) vektör kaydı</div>
    <div style="margin-top:6px;display:flex;flex-direction:column;gap:4px">
      ${docs
        .map(
          (d) =>
            `<div style="font-size:0.82rem">📄 <strong>${esc(d.fileName)}</strong> — ${d.pageCount} sayfa · ${d.chunkCount} chunk · ${d.charCount} karakter <small style="color:var(--ink-muted)">(${esc(d.uploadedAt)})</small></div>`
        )
        .join("")}
    </div>
  `;
}

function renderPoliciesForm(policies) {
  if (!policies.length) {
    $("#hn-policies-inputs").innerHTML = `<div class="empty-box">Henüz çıkarılmış politika bölümü yok. Yukarıdan PDF yükleyerek mağaza bilgi tabanını oluşturabilirsiniz.</div>`;
    return;
  }
  const hints = {
    iade: "İade süresi, fatura şartı, hasarlı ürün prosedürü ve geri ödeme yöntemi",
    iptal: "Siparişin hangi aşamaya kadar iptal edilebileceği ve geri ödeme süresi",
    kargo_muafiyeti: "Standart kargo ücreti ve kaç TL üzeri alışverişte kargo ücreti muafiyeti olduğu",
    kampanyalar: "Aktif indirim oranları, sepet kampanyaları ve promosyon koşulları",
    adres_degisikligi: "Kargo çıkışından önce ve sonra teslimat adresi değişikliği kuralları",
  };
  $("#hn-policies-inputs").innerHTML = policies
    .map(
      (p) => `
    <div class="policy-card">
      <div class="field">
        <label>${esc(p.title)} <small style="font-weight:400;color:var(--ink-muted)">(${esc(hints[p.key] || p.key)})</small></label>
        <textarea rows="3" data-policy-key="${esc(p.key)}" data-policy-title="${esc(p.title)}" required>${esc(p.policyText)}</textarea>
      </div>
    </div>`
    )
    .join("");
}

function renderModelSummary(store, extra = null) {
  const chunks = store.pdfChunkCount ?? 0;
  $("#model-badge-summary").textContent = `Bilgi Tabanı Hazır · ${chunks} PDF Chunk · %${store.modelAccuracy || 100} Doğruluk`;
  $("#hn-train-metrics").innerHTML = `
    <div><strong>Mağaza:</strong> ${esc(store.storeName)}</div>
    <div><strong>Bilgi Tabanı &amp; Mimari:</strong> PdfPig Chunking (${chunks} vektör parçası) + TF-IDF Kosinüs Vektör Arama + L2 Softmax Sınıflandırıcı</div>
    <div><strong>Son İndeksleme / Eğitim:</strong> ${esc(extra?.trainedAt || store.modelTrainedAt || "-")}</div>
    <div><strong>Eğitim Veri Örneği:</strong> ${extra?.sampleCount ?? store.modelSamples} soru-politika çifti</div>
    ${extra ? `<div><strong>Öznitelik Dağarcığı:</strong> ${extra.vocabularySize} terim · <strong>Epoch:</strong> ${extra.epochs} · <strong>Loss:</strong> ${extra.finalLoss}</div>` : ""}
    ${extra ? `<div><strong>Eğitim Süresi:</strong> ${extra.durationMs} ms (Tamamen Yerel CPU)</div>` : ""}
    <div><strong>Model Doğruluğu:</strong> <span class="badge badge-emerald">%${extra?.trainAccuracy ?? store.modelAccuracy}</span></div>
  `;
}

/* ================= Multi-Authorized Face Management ================= */
async function loadAuthorizedFaces() {
  const res = await hnApi("/api/face/authorized");
  hnState.authorizedFaces = Array.isArray(res.items) ? res.items : [];
  updateTopbar();
  renderAuthorizedFacesList();
}

function renderAuthorizedFacesList() {
  const list = hnState.authorizedFaces || [];
  $("#face-train-report").innerHTML = list.length
    ? `<div><strong>✅ ${list.length} Yetkili Kişi Kayıtlı</strong></div><div>Canlı kameradan yüz tanıma ile girişte eşleşen yetkili adıyla karşılama yapılır.</div>`
    : `Henüz yetkili yüz kaydı bulunmuyor. Sol taraftan yetkili adı girip canlı kameradan yüz kaydı ekleyebilirsiniz.`;

  const container = $("#hn-authorized-faces-list");
  if (!container) return;
  if (!list.length) {
    container.innerHTML = `<div class="empty-box">Kayıtlı yetkili bulunmuyor.</div>`;
    return;
  }
  container.innerHTML = list
    .map(
      (item) => `
    <div class="faq-item">
      <div class="faq-item-head">
        <div>
          <strong>👤 ${esc(item.authorizedName)}</strong>
          ${item.roleTitle ? `<span class="badge badge-indigo" style="margin-left:6px">${esc(item.roleTitle)}</span>` : ""}
          <div style="font-size:0.78rem;color:var(--ink-muted);margin-top:3px">${esc(item.samples || 5)} kare · ${esc(item.createdAt || "")}</div>
        </div>
        <button class="btn btn-danger btn-xs" type="button" data-del-auth-face="${item.id}">Sil</button>
      </div>
    </div>`
    )
    .join("");
}

async function submitAuthorizedFaceEnrollment(authorizedName, roleTitle, frames) {
  $("#captured-thumbs-grid").innerHTML = frames
    .slice(0, 12)
    .map((src) => `<img src="${src}" alt="Yetkili yüz karesi" />`)
    .join("");
  $("#face-train-report").textContent = "Yüz vektörü çıkarılıyor ve yetkili kaydı oluşturuluyor...";

  const res = await hnApi("/api/face/train", {
    method: "POST",
    json: { authorizedName, roleTitle, frames },
  });
  hnState.user.faceTrained = true;
  await loadAuthorizedFaces();
  toast(`${authorizedName} için yüz kaydı eklendi!`);
  return res;
}

async function runLiveFaceLogin(frames) {
  const statusEl = $("#face-login-status");
  statusEl.className = "status-note";
  statusEl.textContent = "Canlı kamera görüntüsü yetkili yüz kayıtlarıyla karşılaştırılıyor...";
  statusEl.classList.remove("hidden");

  try {
    const res = await hnApi("/api/auth/face-login", {
      method: "POST",
      json: {
        username: $("#hn-face-user").value.trim(),
        frames,
      },
    });
    const pct = Math.round((res.confidence || 0) * 100);
    const recognizedName = res.authorizedName || res.session?.user?.fullName || "";
    const greeting = recognizedName ? `${recognizedName}, Hoş Geldin` : "Hoş Geldin";
    statusEl.className = "status-note ok";
    statusEl.textContent = `${greeting} (%${pct} eşleşme). Oturum açılıyor...`;
    toast(`${greeting}!`);
    saveHnSession(res.session, recognizedName);
  } catch (err) {
    statusEl.className = "status-note error";
    statusEl.textContent = err.message;
    toast(err.message, true);
  }
}

/* ================= Event Bindings ================= */
function bindEvents() {
  $$(".hn-auth-tab").forEach((tab) => {
    tab.onclick = () => {
      stopCamera();
      $$(".hn-auth-tab").forEach((t) => t.classList.remove("active"));
      tab.classList.add("active");
      const m = tab.dataset.tab;
      $("#hn-form-login").classList.toggle("hidden", m !== "login");
      $("#hn-form-face").classList.toggle("hidden", m !== "face");
      $("#hn-form-register").classList.toggle("hidden", m !== "register");
    };
  });

  // Password Login
  $("#hn-form-login").onsubmit = async (e) => {
    e.preventDefault();
    try {
      const payload = await hnApi("/api/auth/login", {
        method: "POST",
        json: {
          username: $("#hn-login-user").value.trim(),
          password: $("#hn-login-pass").value,
        },
      });
      toast(`${payload.user?.fullName || "Kullanıcı"}, Hoş Geldin!`);
      saveHnSession(payload, "");
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Optional Multi-Authorized Face Toggle in Store Registration
  $("#hn-reg-enable-face").onchange = (e) => {
    const enabled = e.target.checked;
    $("#hn-reg-face-section").classList.toggle("hidden", !enabled);
    if (!enabled) stopCamera();
    renderPendingRegAuthorizedFaces();
  };

  $("#btn-reg-start-cam").onclick = () =>
    startCamera($("#reg-video"), $("#reg-cam-placeholder"), $("#reg-face-guide"), $("#btn-reg-add-auth"));

  $("#btn-reg-add-auth").onclick = async () => {
    const authorizedName = ($("#hn-reg-auth-name")?.value || "").trim();
    const roleTitle = ($("#hn-reg-auth-role")?.value || "").trim();
    if (!authorizedName) {
      toast("Lütfen yetkili kişinin adını girin.", true);
      return;
    }
    const btn = $("#btn-reg-add-auth");
    btn.disabled = true;
    try {
      const frames = await captureBurst($("#reg-video"), 5, 150);
      hnState.pendingAuthorizedFaces.push({ authorizedName, roleTitle, frames });
      $("#hn-reg-auth-name").value = "";
      $("#hn-reg-auth-role").value = "";
      renderPendingRegAuthorizedFaces();
      toast(`${authorizedName} listeye eklendi.`);
    } catch (err) {
      toast(err.message, true);
    } finally {
      if (hnState.activeStream) btn.disabled = false;
    }
  };

  $("#hn-reg-authorized-list").onclick = (e) => {
    const btn = e.target.closest("[data-remove-pending-auth]");
    if (!btn) return;
    const idx = Number(btn.dataset.removePendingAuth);
    hnState.pendingAuthorizedFaces.splice(idx, 1);
    renderPendingRegAuthorizedFaces();
  };

  // Store Registration PDF Selection Preview & Multipart Submission
  const regPdfInput = $("#hn-reg-policy-pdf");
  if (regPdfInput) {
    regPdfInput.onchange = (e) => {
      const file = e.target.files?.[0];
      const info = $("#hn-reg-pdf-info");
      if (!info) return;
      if (!file) {
        info.classList.add("hidden");
        return;
      }
      const kb = Math.max(1, Math.round(file.size / 1024));
      info.className = "status-note ok";
      info.textContent = `✅ Seçilen PDF: ${file.name} (${kb} KB) — Kayıt sırasında ayrıştırılıp vektör deposuna aktarılacak.`;
      info.classList.remove("hidden");
    };
  }

  $("#hn-form-register").onsubmit = async (e) => {
    e.preventDefault();
    const pdfFile = $("#hn-reg-policy-pdf")?.files?.[0];
    if (!pdfFile) {
      toast("Lütfen mağaza politikalarını içeren PDF dosyasını seçin.", true);
      return;
    }
    if (pdfFile.size > 10 * 1024 * 1024) {
      toast("Politika PDF dosyası en fazla 10 MB olabilir.", true);
      return;
    }

    const enableFace = Boolean($("#hn-reg-enable-face")?.checked);
    const authorizedFaces = enableFace ? hnState.pendingAuthorizedFaces : [];
    const submitBtn = $("#hn-form-register button[type='submit']");
    const prevBtnText = submitBtn ? submitBtn.textContent : "";
    if (submitBtn) {
      submitBtn.disabled = true;
      submitBtn.textContent = "PDF Ayrıştırılıyor & Bilgi Tabanı Oluşturuluyor...";
    }

    try {
      const fd = new FormData();
      fd.append("fullName", $("#hn-reg-name").value.trim());
      fd.append("storeName", $("#hn-reg-store").value.trim());
      fd.append("username", $("#hn-reg-user").value.trim());
      fd.append("password", $("#hn-reg-pass").value);
      fd.append("policyPdf", pdfFile);
      fd.append("authorizedFaces", JSON.stringify(authorizedFaces));

      const payload = await hnApi("/api/auth/register", {
        method: "POST",
        body: fd,
      });
      hnState.pendingAuthorizedFaces = [];
      renderPendingRegAuthorizedFaces();
      e.target.reset();
      $("#hn-reg-pdf-info")?.classList.add("hidden");
      toast("Mağaza kaydınız tamamlandı, PDF politikalarınız vektör bilgi tabanına aktarıldı!");
      hnState.view = "policies";
      saveHnSession(payload, "");
    } catch (err) {
      toast(err.message, true);
    } finally {
      if (submitBtn) {
        submitBtn.disabled = false;
        submitBtn.textContent = prevBtnText;
      }
    }
  };

  // Live Camera Face Login
  $("#btn-login-start-cam").onclick = () =>
    startCamera($("#login-video"), $("#login-cam-placeholder"), $("#login-face-guide"), $("#btn-login-scan-face"));

  $("#btn-login-scan-face").onclick = async () => {
    const btn = $("#btn-login-scan-face");
    btn.disabled = true;
    try {
      const frames = await captureBurst($("#login-video"), 5, 150);
      await runLiveFaceLogin(frames);
    } finally {
      if (hnState.activeStream) btn.disabled = false;
    }
  };

  // Platform Nav & Logout
  $$(".hn-nav-btn").forEach((btn) => {
    btn.onclick = () => switchView(btn.dataset.view);
  });

  $("#hn-logout-btn").onclick = async () => {
    try {
      await hnApi("/api/auth/logout", { method: "POST" });
    } catch {}
    clearHnSession();
  };

  $("#btn-refresh-dashboard").onclick = () => loadDashboard(false);

  // Representative Ticket Reply & Close
  $("#hn-active-tickets").onclick = async (e) => {
    const closeBtn = e.target.closest("[data-close-ticket]");
    if (closeBtn) {
      try {
        await hnApi(`/api/tickets/${encodeURIComponent(closeBtn.dataset.closeTicket)}/close`, { method: "POST" });
        delete hnState.replyDrafts[closeBtn.dataset.closeTicket];
        toast("Görüşme çözümlenerek kapatıldı.");
        await loadDashboard(false);
      } catch (err) {
        toast(err.message, true);
      }
      return;
    }

    const replyBtn = e.target.closest("[data-reply-btn]");
    if (replyBtn) {
      const tid = replyBtn.dataset.replyBtn;
      const inp = $(`[data-reply-input="${tid}"]`);
      const text = inp?.value.trim() || "";
      if (!text) return;
      try {
        await hnApi(`/api/tickets/${encodeURIComponent(tid)}/reply`, {
          method: "POST",
          json: { message: text },
        });
        hnState.replyDrafts[tid] = "";
        inp.value = "";
        toast("Müşteriye canlı yanıt gönderildi.");
        await loadDashboard(false);
      } catch (err) {
        toast(err.message, true);
      }
    }
  };

  $("#hn-active-tickets").onkeydown = (e) => {
    if (e.key === "Enter" && e.target.matches("[data-reply-input]")) {
      e.preventDefault();
      const tid = e.target.dataset.replyInput;
      $(`[data-reply-btn="${tid}"]`)?.click();
    }
  };

  // Widget Key Copy & Regenerate
  $("#btn-copy-key").onclick = async () => {
    const key = $("#hn-widget-key").textContent.trim();
    try {
      await navigator.clipboard.writeText(key);
      toast(`Widget anahtarı kopyalandı: ${key}`);
    } catch {
      toast(`Anahtar: ${key}`);
    }
  };

  $("#btn-regen-key").onclick = async () => {
    try {
      const res = await hnApi("/api/store/regenerate-key", { method: "POST" });
      hnState.store.widgetKey = res.widgetKey;
      renderWidgetSection(hnState.store, hnState.dashboard?.faqs || []);
      toast("Yeni mağaza özel Widget API Anahtarı üretildi.");
    } catch (err) {
      toast(err.message, true);
    }
  };

  // FAQs
  $("#hn-form-faq").onsubmit = async (e) => {
    e.preventDefault();
    try {
      await hnApi("/api/faqs", {
        method: "POST",
        json: {
          question: $("#faq-q").value.trim(),
          answer: $("#faq-a").value.trim(),
        },
      });
      e.target.reset();
      toast("Sık sorulan soru eklendi ve politika modeli güncellendi.");
      await loadDashboard(false);
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#hn-faq-list").onclick = async (e) => {
    const btn = e.target.closest("[data-del-faq]");
    if (!btn) return;
    try {
      await hnApi(`/api/faqs/${btn.dataset.delFaq}`, { method: "DELETE" });
      toast("SSS kaydı silindi.");
      await loadDashboard(false);
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Save Policies & Train Model
  $("#hn-form-policies").onsubmit = async (e) => {
    e.preventDefault();
    const btn = $("#btn-save-train-policies");
    btn.disabled = true;
    btn.textContent = "Model Eğitiliyor...";
    try {
      const policies = $$("[data-policy-key]").map((el) => ({
        key: el.dataset.policyKey,
        title: el.dataset.policyTitle,
        policyText: el.value.trim(),
      }));
      const res = await hnApi("/api/policies/save", {
        method: "POST",
        json: { policies },
      });
      await loadDashboard(true);
      renderModelSummary(hnState.store, res);
      toast(`Politikalar kaydedildi ve model ${res.durationMs} ms içinde eğitildi (%${res.trainAccuracy} doğruluk)!`);
    } catch (err) {
      toast(err.message, true);
    } finally {
      btn.disabled = false;
      btn.textContent = "🧠 Politikaları Kaydet & Modelini Eğit";
    }
  };

  $("#btn-retrain-only").onclick = async () => {
    try {
      const res = await hnApi("/api/model/train", { method: "POST" });
      await loadDashboard(false);
      renderModelSummary(hnState.store, res);
      toast(`Model yeniden eğitildi (${res.durationMs} ms · %${res.trainAccuracy} doğruluk).`);
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Live Policy Model Test
  $("#hn-form-test-model").onsubmit = async (e) => {
    e.preventDefault();
    const box = $("#hn-test-result");
    try {
      const res = await hnApi("/api/model/test", {
        method: "POST",
        json: { question: $("#test-question-input").value.trim() },
      });
      const pct = Math.round((res.confidence || 0) * 100);
      box.classList.remove("hidden");
      if (res.escalate) {
        box.className = "status-note error";
        box.innerHTML = `<strong>👨‍💼 Müşteri Temsilcisine Yönlendirilir</strong><br/>Neden: ${esc(res.reason)}`;
      } else {
        box.className = "status-note ok";
        box.innerHTML = `<strong>✅ ${esc(res.categoryTitle)} (%${pct} Güven)</strong><br/>${esc(res.answer)}`;
      }
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Multi-Authorized Face Enrollment in Platform
  $("#btn-train-start-cam").onclick = () =>
    startCamera($("#train-video"), $("#train-cam-placeholder"), $("#train-face-guide"), $("#btn-train-capture"));

  $("#btn-train-capture").onclick = async () => {
    const authorizedName = ($("#hn-auth-person-name")?.value || "").trim();
    const roleTitle = ($("#hn-auth-person-role")?.value || "").trim();
    if (!authorizedName) {
      toast("Lütfen yetkili kişinin adını girin.", true);
      return;
    }

    const btn = $("#btn-train-capture");
    btn.disabled = true;
    const progWrap = $("#train-capture-progress-wrap");
    const progBar = $("#train-capture-progress");
    progWrap.classList.remove("hidden");
    progBar.style.width = "0%";

    const totalFrames = 8;
    const frames = [];
    for (let i = 0; i < totalFrames; i++) {
      frames.push(captureFrameFromVideo($("#train-video")));
      progBar.style.width = `${Math.round(((i + 1) / totalFrames) * 100)}%`;
      await new Promise((r) => setTimeout(r, 160));
    }

    try {
      await submitAuthorizedFaceEnrollment(authorizedName, roleTitle, frames);
      $("#hn-auth-person-name").value = "";
      $("#hn-auth-person-role").value = "";
    } catch (err) {
      $("#face-train-report").textContent = "Hata: " + err.message;
      toast(err.message, true);
    } finally {
      progWrap.classList.add("hidden");
      if (hnState.activeStream) btn.disabled = false;
    }
  };

  $("#hn-authorized-faces-list").onclick = async (e) => {
    const btn = e.target.closest("[data-del-auth-face]");
    if (!btn) return;
    try {
      await hnApi(`/api/face/authorized/${btn.dataset.delAuthFace}`, { method: "DELETE" });
      toast("Yetkili yüz kaydı silindi.");
      await loadAuthorizedFaces();
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#btn-reset-face").onclick = async () => {
    try {
      await hnApi("/api/face/reset", { method: "DELETE" });
      hnState.user.faceTrained = false;
      $("#captured-thumbs-grid").innerHTML = "";
      await loadAuthorizedFaces();
      toast("Tüm yetkili yüz kayıtları sıfırlandı.");
    } catch (err) {
      toast(err.message, true);
    }
  };
}

async function bootstrap() {
  renderPendingRegAuthorizedFaces();
  bindEvents();
  if (hnState.token) {
    try {
      const me = await hnApi("/api/auth/me");
      saveHnSession(me, "");
    } catch {
      clearHnSession();
    }
  }
}

bootstrap();