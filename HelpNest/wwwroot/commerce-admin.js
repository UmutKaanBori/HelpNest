/* Store connection, explicit commerce rules, explainable return reviews and PDF rule proposals. */
const returnsState = { filter: "INCELEMEDE", photoUrls: [] };

function returnBadge(karar) {
  const map = { ONAYLANDI: ["badge-green", "Onaylandı"], INCELEMEDE: ["badge-amber", "İncelemede"], REDDEDILDI: ["badge-red", "Reddedildi"], VAZGECILDI: ["", "Müşteri vazgeçti"] };
  const [cls, label] = map[karar] || ["", karar];
  return `<span class="badge ${cls}">${esc(label)}</span>`;
}

const PRODUCE_TR = { apple: "Elma", banana: "Muz", bellpepper: "Dolmalık biber", bittergourd: "Kudret narı", carrot: "Havuç", cucumber: "Salatalık", mango: "Mango", okra: "Bamya", orange: "Portakal", potato: "Patates", strawberry: "Çilek", tomato: "Domates" };
function describeLabel(label) {
  const m = /^(fresh|rotten)(.+)$/.exec(label || "");
  if (!m) return label || "–";
  return `${PRODUCE_TR[m[2]] || m[2]} · ${m[1] === "rotten" ? "bozulmuş" : "sağlam"}`;
}

async function loadCommerceAdmin() {
  const [policy, connection] = await Promise.all([hnApi("/api/commerce/policy"), hnApi("/api/store/connection")]);
  $("#store-connector-type").value = connection.connectorType;
  $("#store-api-url").value = connection.apiBaseUrl || "";
  $("#store-credential-ref").value = connection.credentialRef || "";
  updateStoreConnectionFields();
  const platform = connection.connectorType === "woocommerce" ? "WooCommerce" : "Yerel örnek mağaza";
  const status = $("#store-connection-status");
  const ok = connection.status !== "error" && connection.status !== "not_tested";
  status.className = `status-note ${connection.status === "error" ? "error" : ok ? "ok" : ""}`;
  status.innerHTML = `<span><strong>${platform}</strong> — ${
    connection.status === "error" ? `test başarısız: ${esc(connection.lastError)}` :
    connection.status === "not_tested" ? "kaydedildi, henüz test edilmedi." :
    connection.connectorType === "manav_local" ? "hazır." : "bağlantı doğrulandı."
  }<br/><span class="tiny">Asistanın kullanabildiği araçlar: ${connection.allowedTools.map(esc).join(", ") || "yok"}</span></span>`;
  $("#cp-days").value = policy.returnDays;
  $("#cp-confidence").value = policy.threshold;
  $("#cp-free").value = policy.freeShipping / 100;
  $("#cp-shipping").value = policy.shipping / 100;
  $("#cp-enabled").checked = policy.returnsEnabled;
}

function updateStoreConnectionFields() {
  const woo = $("#store-connector-type").value === "woocommerce";
  $("#store-api-url").closest("label").hidden = !woo;
  $("#store-credential-ref").closest("label").hidden = !woo;
  $("#commerce-bind").hidden = woo;
}

/* ---------- Return reviews ---------- */
async function loadReturnReviews() {
  const list = $("#commerce-return-list");
  returnsState.photoUrls.forEach((u) => URL.revokeObjectURL(u));
  returnsState.photoUrls = [];
  const returns = await hnApi("/api/commerce/returns");
  const pending = returns.filter((r) => r.karar === "INCELEMEDE").length;
  const badge = $("#hn-returns-badge");
  if (badge) { badge.textContent = String(pending); badge.classList.toggle("hot", pending > 0); }

  const shown = returnsState.filter === "ALL" ? returns : returns.filter((r) => r.karar === "INCELEMEDE");
  if (!shown.length) {
    list.innerHTML = `<div class="empty">${returnsState.filter === "ALL" ? "Henüz iade talebi yok." : "İncelemeyi bekleyen iade yok. Model ve kurallar diğerlerini otomatik çözdü."}</div>`;
    return;
  }

  list.innerHTML = shown.map((r) => {
    const detail = UI.parseJson(r.ml_detail) || {};
    const a = detail.analysis;
    const checks = detail.checks || [];
    const productBars = a?.products?.length
      ? UI.bars(a.products.slice(0, 3).map((p) => ({ label: p.productTr, value: p.p })))
      : `<p class="small muted">Bu kayıt için ayrıntılı model çıktısı yok (eski kayıt veya test sınıflandırıcısı).</p>`;
    const rot = a ? a.rotProbability : null;
    return `
    <article class="return-card">
      <div class="return-photo"><img data-return-photo="${r.id}" alt="İade ürün görseli" /></div>
      <div class="return-col">
        <div class="row-between"><strong>İade #${r.id}</strong>${returnBadge(r.karar)}</div>
        <div class="small text-2">${esc(r.musteri)} · Sipariş #${r.siparis_id} · <strong>${esc(r.urun_ad)}</strong> · ${UI.tl((r.tutar_kurus || 0) / 100)}</div>
        <div class="quote">“${esc(r.musteri_aciklama || "Açıklama yok")}”</div>
        <div class="section-title mt-1">Kontroller</div>
        ${UI.checklist(checks) || `<p class="small muted">Kontrol kaydı yok.</p>`}
      </div>
      <div class="return-col">
        <div class="row-between"><span class="section-title">Model ne gördü?</span><span class="tiny muted">${esc(r.tarih)}</span></div>
        <div class="verdict">
          ${UI.ring(r.guven, UI.pct(r.guven), r.guven >= (detail.threshold || 0.8) ? "var(--accent)" : "var(--warn)")}
          <div><strong>${esc(describeLabel(r.ai_tahmin))}</strong><div class="tiny muted">En olası sınıf ve güven</div></div>
        </div>
        <div class="section-title">Ürün olasılıkları</div>
        ${productBars}
        ${rot !== null ? `<div class="row-between small"><span class="muted">Bozulma olasılığı</span><strong>${UI.pct(rot, 1)}</strong></div><div class="meter ${rot > 0.5 ? "warn" : ""}"><span style="width:${rot * 100}%"></span></div>` : ""}
        ${a?.quality?.issues?.length ? `<div class="note warn small">${a.quality.issues.map(esc).join(" ")}</div>` : ""}
        ${r.karar === "INCELEMEDE" ? `
          <div class="return-actions">
            <button class="btn btn-primary grow" data-review="${r.id}" data-decision="ONAYLANDI" data-amount="${r.tutar_kurus || 0}" type="button">Onayla · ${UI.tl((r.tutar_kurus || 0) / 100)} iade et</button>
            <button class="btn btn-danger" data-review="${r.id}" data-decision="REDDEDILDI" type="button">Reddet</button>
          </div>` : ""}
      </div>
    </article>`;
  }).join("");

  for (const img of document.querySelectorAll("[data-return-photo]")) {
    fetch(`/api/commerce/returns/${img.dataset.returnPhoto}/photo`, { headers: { Authorization: `Bearer ${hnState.token}` } })
      .then(async (res) => { if (!res.ok) return; const url = URL.createObjectURL(await res.blob()); returnsState.photoUrls.push(url); img.src = url; })
      .catch(() => {});
  }
}

/* ---------- PDF rule proposals ---------- */
async function loadProposals() {
  const box = $("#hn-proposals");
  let items = [];
  try { items = await hnApi("/api/policies/proposals"); } catch { items = []; }
  if (!items.length) {
    box.innerHTML = `<div class="empty">Henüz kural önerisi yok. Politika PDF'i yüklediğinizde çıkarılan kurallar burada incelemenizi bekler.</div>`;
    return;
  }
  const fmt = (rules) => {
    const parts = [];
    const add = (key, label, value) => {
      if (value == null) return;
      const source = rules.evidence?.[key];
      parts.push(`<li>${label}: <strong>${esc(value)}</strong>${source ? `<div class="tiny muted">Sayfa ${esc(source.page)}: “${esc(source.quote)}”</div>` : `<div class="tiny muted">Kaynak cümlesini PDF'de doğrulayın.</div>`}</li>`);
    };
    add('returnDays', 'İade süresi', rules.returnDays == null ? null : `${rules.returnDays} gün`);
    add('freeShippingKurus', 'Ücretsiz kargo', rules.freeShippingKurus == null ? null : UI.tl(rules.freeShippingKurus / 100));
    add('shippingKurus', 'Kargo bedeli', rules.shippingKurus == null ? null : UI.tl(rules.shippingKurus / 100));
    add('returnsEnabled', 'İade', rules.returnsEnabled == null ? null : rules.returnsEnabled ? 'açık' : 'kapalı');
    add('visualRequired', 'Görsel', rules.visualRequired == null ? null : rules.visualRequired ? 'gerekli' : 'gerekli değil');
    add('confidenceThreshold', 'Görsel güven eşiği', rules.confidenceThreshold == null ? null : `%${Math.round(rules.confidenceThreshold * 100)} (otomatik uygulanmaz)`);
    for (const [key, label] of [
      ['cancellationConditions', 'İptal koşulları'], ['addressChangeConditions', 'Adres değişikliği'],
      ['refundMethod', 'İade yöntemi'], ['campaignRules', 'Kampanya'], ['accountDeletionConditions', 'Hesap silme']
    ]) add(key, label, rules[key]);
    return parts.length ? `<ul class="items">${parts.join('')}</ul>` : "Çıkarılabilir kural bulunamadı";
  };
  const status = { PENDING: ["badge-amber", "Onay bekliyor"], APPROVED: ["badge-green", "Sayısal kurallar uygulandı"], REJECTED: ["", "Reddedildi"] };
  box.innerHTML = items.map((p) => `
    <div class="proposal">
      <div class="row-between"><strong class="small">v${p.version} · ${esc(p.fileName)}</strong><span class="badge ${status[p.status]?.[0] || ""}">${status[p.status]?.[1] || esc(p.status)}</span></div>
      <div class="small text-2">${fmt(p.rules || {})}</div>
      <div class="tiny muted">Kaynak belge: ${esc(p.fileName)}</div>
      ${p.uncertainty ? `<div class="note warn small">${esc(p.uncertainty)}</div>` : ""}
      ${p.status === "PENDING" ? `<div class="row"><button class="btn btn-primary btn-sm" data-proposal="${p.id}" data-act="approve" data-conflict="${/çelişen/i.test(p.uncertainty || "")}" type="button">Sayısal kuralları onayla ve uygula</button><button class="btn btn-ghost btn-sm" data-proposal="${p.id}" data-act="reject" type="button">Reddet</button></div>` : ""}
    </div>`).join("");
}

/* ---------- Events ---------- */
$("#commerce-bind").onclick = async () => {
  try { await hnApi("/api/store/bind-commerce", { method: "POST" }); toast("Widget mağaza vitrinine bağlandı."); }
  catch (e) { toast(e.message, true); }
};
$("#store-connector-type").onchange = updateStoreConnectionFields;
$("#store-connection-form").onsubmit = async (e) => {
  e.preventDefault();
  try {
    const connectorType = $("#store-connector-type").value;
    await hnApi("/api/store/connection", { method: "POST", json: {
      connectorType,
      apiBaseUrl: connectorType === "woocommerce" ? $("#store-api-url").value : "",
      credentialRef: connectorType === "woocommerce" ? $("#store-credential-ref").value : "",
    } });
    await loadCommerceAdmin();
    toast("Bağlantı kaydedildi.");
  } catch (err) { toast(err.message, true); }
};
$("#store-connection-test").onclick = async () => {
  try {
    const result = await hnApi("/api/store/connection/test", { method: "POST" });
    toast(result.ok ? "Bağlantı başarılı." : `Bağlantı hatası: ${result.error}`, !result.ok);
    await loadCommerceAdmin();
  } catch (err) { toast(err.message, true); }
};
$("#commerce-policy-form").onsubmit = async (e) => {
  e.preventDefault();
  try {
    await hnApi("/api/commerce/policy", { method: "PUT", json: {
      returnDays: Number($("#cp-days").value),
      threshold: Number($("#cp-confidence").value),
      freeShipping: Math.round(Number($("#cp-free").value) * 100),
      shipping: Math.round(Number($("#cp-shipping").value) * 100),
      returnsEnabled: $("#cp-enabled").checked,
    } });
    toast("Kurallar kaydedildi.");
  } catch (err) { toast(err.message, true); }
};

if ($("#returns-filter")) $("#returns-filter").onclick = (e) => {
  const b = e.target.closest("[data-filter]");
  if (!b) return;
  returnsState.filter = b.dataset.filter;
  $$("#returns-filter button").forEach((x) => x.classList.toggle("active", x === b));
  loadReturnReviews().catch((err) => toast(err.message, true));
};
if ($("#commerce-return-list")) $("#commerce-return-list").onclick = async (e) => {
  const b = e.target.closest("[data-review]");
  if (!b) return;
  const approve = b.dataset.decision === "ONAYLANDI";
  const ok = await UI.confirm({
    title: approve ? "İade onaylansın mı?" : "İade reddedilsin mi?",
    bodyHtml: approve ? `${UI.tl(Number(b.dataset.amount) / 100)} müşterinin cüzdanına bir kez aktarılır. Kararınız modelin kalibrasyonu için etiket olarak da kullanılır.` : "Müşteri destek görüşmesinden sonucu görür. Kararınız kalibrasyon verisine eklenir.",
    confirmText: approve ? "Onayla" : "Reddet",
    danger: !approve,
  });
  if (!ok) return;
  b.disabled = true;
  try {
    await hnApi(`/api/commerce/returns/${b.dataset.review}/review`, { method: "POST", json: { decision: b.dataset.decision } });
    toast(approve ? "İade onaylandı." : "İade reddedildi.");
    await loadReturnReviews();
  } catch (err) { toast(err.message, true); b.disabled = false; }
};

$("#hn-proposals").onclick = async (e) => {
  const b = e.target.closest("[data-proposal]");
  if (!b) return;
  try {
    if (b.dataset.act === "approve") {
      const conflict = b.dataset.conflict === "true";
      if (conflict && !(await UI.confirm({ title: "Çelişen kurallar var", bodyHtml: "Bu öneri mevcut kurallarla çelişiyor. Yine de uygulansın mı?", confirmText: "Uygula" }))) return;
      await hnApi(`/api/policies/proposals/${b.dataset.proposal}/approve`, { method: "POST", json: { acceptConflicts: conflict } });
      toast("Sayısal kurallar uygulandı; diğer koşullar bilgi tabanında kullanılacak.");
    } else {
      await hnApi(`/api/policies/proposals/${b.dataset.proposal}/reject`, { method: "POST" });
      toast("Öneri reddedildi.");
    }
    await loadProposals();
  } catch (err) { toast(err.message, true); }
};

// Arama indeksi arka planda kurulur; bitene kadar düğmede durum gösterilir (en fazla ~2 dk).
async function watchIndex(btn) {
  for (let i = 0; i < 60; i++) {
    let s;
    try { s = await hnApi("/api/knowledge/index-status"); } catch { return; }
    if (s.state === "hazir") { toast("Bilgi bankası arama indeksi hazır."); return; }
    if (s.state === "hata") { toast("Arama indeksi kurulamadı: " + (s.error || "bilinmeyen hata"), true); return; }
    if (s.state === "bilinmiyor") return;
    btn.disabled = true;
    btn.textContent = s.state === "sirada" ? "İndeksleme sırada…" : "İndeksleniyor…";
    await new Promise((r) => setTimeout(r, 2000));
    btn.disabled = false;
    btn.textContent = "PDF yükle ve indeksle";
  }
}
$("#policy-pdf").onchange = (e) => { $("#policy-pdf-name").textContent = e.target.files?.[0]?.name || "Dosya seçilmedi"; };
$("#policy-pdf-form").onsubmit = async (e) => {
  e.preventDefault();
  const fd = new FormData();
  fd.append("file", $("#policy-pdf").files[0]);
  fd.append("replace", $("#policy-pdf-replace")?.checked ? "true" : "false");
  const btn = e.target.querySelector("button[type=submit]");
  btn.disabled = true;
  btn.textContent = "İndeksleniyor…";
  try {
    const r = await hnApi("/api/policies/pdf", { method: "POST", body: fd });
    toast(r.detail);
    $("#policy-pdf-form").reset();
    $("#policy-pdf-name").textContent = "Dosya seçilmedi";
    if (typeof refreshSetupState === "function") await refreshSetupState();
    watchIndex(btn);
    await loadDashboard(true);
    await loadProposals();
  } catch (err) { toast(err.message, true); }
  finally { btn.disabled = false; btn.textContent = "PDF yükle ve indeksle"; }
};
