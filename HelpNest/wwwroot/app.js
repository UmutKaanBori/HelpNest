const hnState = {
  token: localStorage.getItem("helpnest_token") || "",
  authMethod: "password",
  user: null,
  store: null,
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
  ["#login-video", "#train-video"].forEach((sel) => {
    const v = $(sel);
    if (v) {
      v.srcObject = null;
      v.classList.add("hidden");
    }
  });
  $("#login-cam-placeholder")?.classList.remove("hidden");
  $("#train-cam-placeholder")?.classList.remove("hidden");
  $("#login-face-guide")?.classList.add("hidden");
  $("#train-face-guide")?.classList.add("hidden");
  if ($("#btn-login-scan-face")) $("#btn-login-scan-face").disabled = true;
  if ($("#btn-train-capture")) $("#btn-train-capture").disabled = true;
}

async function startCamera(videoEl, placeholderEl, guideEl, actionBtn) {
  stopCamera();
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
    toast("Tarayıcınız kamera erişimini desteklemiyor. Fotoğraf dosyası yükleme seçeneğini kullanabilirsiniz.", true);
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

function fileToDataUrl(file) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = () => reject(new Error("Dosya okunamadı."));
    reader.readAsDataURL(file);
  });
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/* ================= Session & Navigation ================= */
function saveHnSession(payload) {
  stopCamera();
  hnState.token = payload.token;
  hnState.authMethod = payload.authMethod || "password";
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
  localStorage.removeItem("helpnest_token");
  if (hnState.pollTimer) clearInterval(hnState.pollTimer);
  $("#hn-app-shell").classList.add("hidden");
  $("#hn-auth-screen").classList.remove("hidden");
}

function updateTopbar() {
  if (!hnState.user || !hnState.store) return;
  $("#hn-user-name").textContent = hnState.user.fullName;
  $("#hn-store-badge").textContent = hnState.store.storeName;
  $("#hn-auth-method").textContent =
    hnState.authMethod === "face_model" ? "📷 Yüz Tanıma Modeli ile Giriş" : "🔑 Şifre ile Giriş";

  const pill = $("#face-status-pill");
  if (hnState.user.faceTrained) {
    pill.textContent = `Model Eğitildi (${hnState.user.faceSamples} Yüz Karesi)`;
    pill.className = "badge badge-emerald";
  } else {
    pill.textContent = "Henüz Eğitilmedi";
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
  if (viewName === "face") renderFaceStatusCard();
}

/* ================= Dashboard Rendering ================= */
async function loadDashboard(renderPoliciesToo = false) {
  // Preserve agent reply input drafts before re-rendering tickets
  $$("[data-reply-input]").forEach((inp) => {
    hnState.replyDrafts[inp.dataset.replyInput] = inp.value;
  });

  const data = await hnApi("/api/dashboard");
  hnState.dashboard = data;
  hnState.store = data.store;

  $("#hn-queue-badge").textContent = String(data.stats.activeQueue || 0);
  $("#active-queue-count-label").textContent = `${data.stats.activeQueue || 0} bekleyen`;

  renderKpis(data.stats);
  renderTickets(data.tickets);
  renderWidgetSection(data.store, data.faqs);
  if (renderPoliciesToo || !$("#hn-policies-inputs").children.length) {
    renderPoliciesForm(data.policies);
  }
  renderModelSummary(data.store);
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
          ${t.escalationReason ? `<div class="ticket-reason">⚠️ Yönlendirme Nedeni: ${esc(t.escalationReason)}</div>` : ""}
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

function renderPoliciesForm(policies) {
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
  $("#model-badge-summary").textContent = `Modeli Hazır · %${store.modelAccuracy || 100} Doğruluk`;
  $("#hn-train-metrics").innerHTML = `
    <div><strong>Mağaza:</strong> ${esc(store.storeName)}</div>
    <div><strong>Model Mimarisi:</strong> TF-IDF + Türkçe Kök/Karakter N-Gram + L2 Softmax Lojistik Regresyon</div>
    <div><strong>Son Eğitim Zamanı:</strong> ${esc(extra?.trainedAt || store.modelTrainedAt || "-")}</div>
    <div><strong>Eğitim Veri Örneği:</strong> ${extra?.sampleCount ?? store.modelSamples} sentezlenmiş soru-politika çifti</div>
    ${extra ? `<div><strong>Öznitelik Dağarcığı:</strong> ${extra.vocabularySize} terim · <strong>Epoch:</strong> ${extra.epochs} · <strong>Loss:</strong> ${extra.finalLoss}</div>` : ""}
    ${extra ? `<div><strong>Eğitim Süresi:</strong> ${extra.durationMs} ms (Tamamen Yerel CPU)</div>` : ""}
    <div><strong>Eğitim Doğruluğu:</strong> <span class="badge badge-emerald">%${extra?.trainAccuracy ?? store.modelAccuracy}</span></div>
  `;
}

function renderFaceStatusCard(report = null) {
  if (report) {
    $("#face-train-report").innerHTML = `
      <div><strong>✅ Yüz Profili Kaydedildi!</strong></div>
      <div><strong>Tespit Edilen Geçerli Yüz Karesi:</strong> ${report.valid_faces}</div>
      <div>Yüz kareleri algılandı, hizalandı ve profiliniz oluşturuldu.</div>
      <div style="margin-top:6px;color:var(--emerald)">Artık çıkış yapıp HelpNest giriş ekranında <strong>"📷 Yüz Tanıma ile Giriş"</strong> sekmesini kullanabilirsiniz.</div>
    `;
    return;
  }
  if (hnState.user?.faceTrained) {
    $("#face-train-report").innerHTML = `
      <div><strong>✅ Yüz Tanıma Modeliniz Aktif</strong></div>
      <div><strong>Kayıtlı Yüz Karesi:</strong> ${hnState.user.faceSamples} kare</div>
      <div><strong>Son Eğitim Tarihi:</strong> ${esc(hnState.user.faceTrainedAt || "-")}</div>
      <div style="margin-top:6px;color:var(--ink-muted)">İstediğiniz zaman yeni kareler çekerek modelinizi güncelleyebilirsiniz.</div>
    `;
  } else {
    $("#face-train-report").innerHTML =
      "Henüz yüz tanıma modeli eğitilmedi. Sol taraftan kamerayı açıp 16 kare çekerek veya yüz fotoğraflarınızı yükleyerek birkaç saniye içinde eğitebilirsiniz.";
  }
}

/* ================= Face Training & Face Login Execution ================= */
async function submitFaceTrainingFrames(frames) {
  $("#captured-thumbs-grid").innerHTML = frames
    .slice(0, 12)
    .map((src) => `<img src="${src}" alt="Yakalanan yüz karesi" />`)
    .join("");
  $("#face-train-report").textContent = "Yüz kareleri doğrulanıyor ve profil oluşturuluyor...";

  const report = await hnApi("/api/face/train", {
    method: "POST",
    json: { frames },
  });
  hnState.user.faceTrained = true;
  hnState.user.faceSamples = report.valid_faces;
  hnState.user.faceTrainedAt = report.trained_at || "Az önce";
  updateTopbar();
  renderFaceStatusCard(report);
  toast("Yüz tanıma modeli başarıyla eğitildi!");
}

async function runFaceLoginWithFrames(frames) {
  const statusEl = $("#face-login-status");
  statusEl.className = "status-note";
  statusEl.textContent = "Yüzünüz yerel modelle karşılaştırılıyor...";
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
    statusEl.className = "status-note ok";
    statusEl.textContent = `Yüz doğrulandı (%${pct} eşleşme). Oturum açılıyor...`;
    toast(`Yüz tanıma başarılı (%${pct} benzerlik)!`);
    saveHnSession(res.session);
  } catch (err) {
    statusEl.className = "status-note error";
    statusEl.textContent = err.message;
    toast(err.message, true);
  }
}

/* ================= Event Bindings ================= */
function bindEvents() {
  // Auth Tabs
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
      toast("HelpNest'e hoş geldiniz!");
      saveHnSession(payload);
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Store Registration
  $("#hn-form-register").onsubmit = async (e) => {
    e.preventDefault();
    try {
      const payload = await hnApi("/api/auth/register", {
        method: "POST",
        json: {
          fullName: $("#hn-reg-name").value.trim(),
          storeName: $("#hn-reg-store").value.trim(),
          username: $("#hn-reg-user").value.trim(),
          password: $("#hn-reg-pass").value,
        },
      });
      toast("Mağaza kaydınız, özel Widget API anahtarınız ve başlangıç politika modeliniz oluşturuldu!");
      hnState.view = "widget";
      saveHnSession(payload);
    } catch (err) {
      toast(err.message, true);
    }
  };

  // Face Login Camera & File Fallback
  $("#btn-login-start-cam").onclick = () =>
    startCamera($("#login-video"), $("#login-cam-placeholder"), $("#login-face-guide"), $("#btn-login-scan-face"));

  $("#btn-login-scan-face").onclick = async () => {
    const btn = $("#btn-login-scan-face");
    btn.disabled = true;
    const frames = [];
    for (let i = 0; i < 5; i++) {
      frames.push(captureFrameFromVideo($("#login-video")));
      await sleep(140);
    }
    await runFaceLoginWithFrames(frames);
    if (hnState.activeStream) btn.disabled = false;
  };

  $("#login-face-file").onchange = async (e) => {
    const files = Array.from(e.target.files || []).slice(0, 20);
    if (files.length < 4) { toast("En az 4 farklı yüz karesi seçin.", true); return; }
    const frames = await Promise.all(files.map(fileToDataUrl));
    await runFaceLoginWithFrames(frames);
    e.target.value = "";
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

  // Support pressing Enter inside reply input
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
    btn.textContent = "Modeli Eğitiliyor...";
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
      toast(`Politikalar kaydedildi ve modeli ${res.durationMs} ms içinde eğitildi (%${res.trainAccuracy} doğruluk)!`);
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
      toast(`modeli yeniden eğitildi (${res.durationMs} ms · %${res.trainAccuracy} doğruluk).`);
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

  // Face Model Training Tab
  $("#btn-train-start-cam").onclick = () =>
    startCamera($("#train-video"), $("#train-cam-placeholder"), $("#train-face-guide"), $("#btn-train-capture"));

  $("#btn-train-capture").onclick = async () => {
    const btn = $("#btn-train-capture");
    btn.disabled = true;
    const progWrap = $("#train-capture-progress-wrap");
    const progBar = $("#train-capture-progress");
    progWrap.classList.remove("hidden");
    progBar.style.width = "0%";

    const totalFrames = 16;
    const frames = [];
    for (let i = 0; i < totalFrames; i++) {
      frames.push(captureFrameFromVideo($("#train-video")));
      progBar.style.width = `${Math.round(((i + 1) / totalFrames) * 100)}%`;
      await sleep(180);
    }

    try {
      await submitFaceTrainingFrames(frames);
    } catch (err) {
      $("#face-train-report").textContent = "Hata: " + err.message;
      toast(err.message, true);
    } finally {
      progWrap.classList.add("hidden");
      if (hnState.activeStream) btn.disabled = false;
    }
  };

  $("#btn-train-from-files").onclick = async () => {
    const files = Array.from($("#train-face-files").files || []);
    if (files.length < 4) {
      toast("Lütfen en az 4 adet yüz fotoğrafı seçin.", true);
      return;
    }
    try {
      const frames = await Promise.all(files.slice(0, 20).map(fileToDataUrl));
      await submitFaceTrainingFrames(frames);
    } catch (err) {
      toast(err.message, true);
    }
  };

  $("#btn-reset-face").onclick = async () => {
    try {
      await hnApi("/api/face/reset", { method: "DELETE" });
      hnState.user.faceTrained = false;
      hnState.user.faceSamples = 0;
      updateTopbar();
      $("#captured-thumbs-grid").innerHTML = "";
      renderFaceStatusCard();
      toast("Yüz tanıma verileriniz sıfırlandı.");
    } catch (err) {
      toast(err.message, true);
    }
  };
}

async function bootstrap() {
  bindEvents();
  if (hnState.token) {
    try {
      const me = await hnApi("/api/auth/me");
      saveHnSession(me);
    } catch {
      clearHnSession();
    }
  }
}

bootstrap();

