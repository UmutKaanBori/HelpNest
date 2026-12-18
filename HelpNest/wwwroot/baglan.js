// Tek tıkla bağlanma onay sayfası (eklenti seti Prompt 02). Gizli değer görmez; yalnızca kısa ömürlü kodu
// eklentinin dönüş adresine taşır. Kod sunucudan sunucuya değiştirilir.
(() => {
  const $ = (s) => document.querySelector(s);
  const q = new URLSearchParams(location.search);
  const site = q.get("site") || "", back = q.get("return") || "", state = q.get("state") || "";
  const level = ["catalog_only", "order_read", "return_request"].includes(q.get("level")) ? q.get("level") : "catalog_only";
  const levels = {
    catalog_only: ["Yalnızca katalog (pilot)", ["Ürünleri, fiyatları ve stokları okur", "Politika belgenizden soruları cevaplar"]],
    order_read: ["Sipariş durumunu okuyabilir", ["Ürünleri, fiyatları ve stokları okur", "Oturum açmış müşteriye yalnızca kendi siparişinin durumunu söyler"]],
    return_request: ["Temsilci onaylı iade talebi", ["Ürünleri ve müşterinin kendi siparişlerini okur", "Siparişe özel not olarak iade talebi açar; onay sizdedir"]],
  };
  const err = (m) => { const e = $("#err"); e.textContent = m; e.classList.remove("hidden"); };
  const api = async (path, opts = {}) => {
    const headers = { "Content-Type": "application/json" };
    const t = localStorage.getItem("helpnest_token");
    if (t) headers.Authorization = `Bearer ${t}`;
    const r = await fetch(path, { ...opts, headers });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw Object.assign(new Error(d.detail || `HTTP ${r.status}`), { status: r.status });
    return d;
  };
  if (!site || !back || !state) { err("Bağlantı isteği eksik. WordPress'teki HelpNest menüsünden yeniden başlatın."); return; }
  let siteHost = site;
  try { siteHost = new URL(site).host; } catch { err("Site adresi geçersiz."); return; }

  async function showConsent() {
    let me;
    try { me = await api("/api/auth/me"); } catch { $("#login").classList.remove("hidden"); return; }
    $("#login").classList.add("hidden");
    $("#c-site").textContent = siteHost;
    $("#c-store").textContent = me.store?.storeName || "—";
    $("#c-level").textContent = levels[level][0];
    $("#c-perms").replaceChildren(...levels[level][1].map((t) => Object.assign(document.createElement("li"), { textContent: t })));
    $("#consent").classList.remove("hidden");
  }
  const saveSession = (p) => { localStorage.setItem("helpnest_token", p.token); return showConsent(); };

  $("#to-register").onclick = (e) => { e.preventDefault(); $("#login-form").classList.add("hidden"); $("#register-form").classList.remove("hidden"); };
  $("#login-form").onsubmit = async (e) => {
    e.preventDefault();
    try { await saveSession(await api("/api/auth/login", { method: "POST", body: JSON.stringify({ username: $("#l-user").value, password: $("#l-pass").value }) })); }
    catch (x) { err(x.message); }
  };
  $("#register-form").onsubmit = async (e) => {
    e.preventDefault();
    const fd = new FormData();
    fd.append("fullName", $("#r-name").value); fd.append("storeName", $("#r-store").value);
    fd.append("username", $("#r-user").value); fd.append("password", $("#r-pass").value);
    try {
      const r = await fetch("/api/auth/register", { method: "POST", body: fd });
      const d = await r.json();
      if (!r.ok) throw new Error(d.detail || `HTTP ${r.status}`);
      await saveSession(d);
    } catch (x) { err(x.message); }
  };
  $("#approve").onclick = async () => {
    $("#approve").disabled = true;
    try { const r = await api("/api/connect/approve", { method: "POST", body: JSON.stringify({ site, return: back, state, level }) }); location.href = r.redirect; }
    catch (x) { err(x.message); $("#approve").disabled = false; }
  };
  $("#cancel").onclick = (e) => {
    e.preventDefault();
    // Dönüş adresi sunucuda doğrulanmadan kullanılmaz; vazgeçince yalnızca sayfayı kapatma önerilir.
    err("Bağlantı iptal edildi. Bu sekmeyi kapatabilirsiniz.");
    $("#consent").classList.add("hidden");
  };
  showConsent();
})();
