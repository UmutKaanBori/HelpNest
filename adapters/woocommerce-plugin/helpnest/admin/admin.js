/* HelpNest yönetim ekranları. Veriler /wp-json/helpnest/v1/ vekilinden gelir (wp.apiFetch nonce'u kendisi ekler). */
(function () {
	const cfg = window.HelpNestAdmin || {};
	const api = (path, opts = {}) => wp.apiFetch({ path: "/helpnest/v1/" + path, ...opts });
	const panel = (path, opts) => api("panel/" + path.replace(/^\//, ""), opts);
	const $ = (s, r = document) => r.querySelector(s);
	const esc = (v) => String(v == null ? "" : v).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
	const pct = (v) => (v == null ? "—" : "%" + (v * 100).toFixed(1));
	const fail = (el, e) => { if (el) el.innerHTML = `<div class="notice notice-error inline"><p>${esc(e.message || e)}</p></div>`; };
	const statusTr = { ai: "Asistanda", waiting: "Temsilci bekliyor", agent: "Temsilcide", resolved: "Çözüldü" };

	const open = $("#helpnest-open-panel");
	if (open) open.onclick = async () => {
		open.disabled = true;
		try { const r = await api("sso", { method: "POST" }); window.open(r.url, "_blank", "noopener"); }
		catch (e) { alert(e.message); } finally { open.disabled = false; }
	};

	async function overview(el) {
		const [st, rep, inbox] = await Promise.all([api("status"), panel("api/reports"), panel("api/inbox?status=waiting")]);
		const today = new Date().toISOString().slice(0, 10);
		const day = await panel(`api/reports?from=${today}&to=${today}`).catch(() => null);
		const n = (v) => (v == null ? "0" : String(v));
		el.innerHTML = `
			<div class="helpnest-kpis">
				<div class="card"><span>Bağlantı</span><strong>${st.connected ? "Bağlı" : "Yok"}</strong><small>${esc(st.store_name || "")}</small></div>
				<div class="card"><span>Bugün görüşme</span><strong>${n(day && day.conversations)}</strong></div>
				<div class="card"><span>Bugün asistanın çözdüğü</span><strong>${day && !day.empty ? pct(day.aiOnlyRate) : "—"}</strong></div>
				<div class="card"><span>Bugün aktarılan</span><strong>${day && !day.empty ? pct(day.handoffRate) : "—"}</strong></div>
			</div>
			${st.policy_chunks ? "" : `<div class="notice notice-warning inline"><p><strong>Kurulum eksik:</strong> politika PDF'inizi <a href="admin.php?page=helpnest-setup">Kurulum</a> ekranından yükleyin. Widget anahtarı bu adımdan sonra açılır.</p></div>`}
			<h2>Son aktarımlar</h2>
			<table class="widefat striped"><thead><tr><th>Müşteri</th><th>Neden</th><th>Bekleme</th></tr></thead><tbody>
			${(inbox.tickets || []).slice(0, 5).map((t) => `<tr><td><a href="admin.php?page=helpnest-inbox#${esc(t.id)}">${esc(t.customer)}</a></td><td>${esc(t.escalationReason || "—")}</td><td>${t.waitingMinutes ? t.waitingMinutes + " dk" : "—"}</td></tr>`).join("") || `<tr><td colspan="3">Temsilci bekleyen görüşme yok.</td></tr>`}
			</tbody></table>
			<p class="description">Son 30 gün: ${n(rep.conversations)} görüşme · asistanın çözdüğü ${rep.empty ? "—" : pct(rep.aiOnlyRate)} · aktarım ${rep.empty ? "—" : pct(rep.handoffRate)}</p>`;
	}

	// Form işleyicileri beklemeden bağlanır: aksi hâlde veri gelmeden basılan düğme formu tarayıcıyla gönderir.
	function bindSetupForms() {
		const wf = $("#helpnest-widget-form");
		if (wf) wf.onsubmit = async (ev) => {
			ev.preventDefault();
			const msg = $(".helpnest-msg", wf);
			try { await panel("api/widget-settings", { method: "PUT", data: { position: wf.position.value, color: wf.color.value, greeting: wf.greeting.value } }); msg.textContent = "Kaydedildi."; }
			catch (e) { msg.textContent = e.message; }
		};
		const pf = $("#helpnest-pdf-form");
		if (pf) pf.onsubmit = async (ev) => {
			ev.preventDefault();
			const msg = $(".helpnest-msg", pf), body = new FormData(pf);
			msg.textContent = "Yükleniyor…";
			try { const r = await api("policy-pdf", { method: "POST", body }); msg.textContent = r.detail || "Yüklendi."; setupStatus(); }
			catch (e) { msg.textContent = e.message; }
		};
	}

	async function setupStatus() {
		const box = $("#helpnest-setup-status");
		try {
			const st = await api("status");
			const lv = { catalog_only: "Yalnızca katalog", order_read: "Sipariş durumunu okuyabilir", return_request: "Temsilci onaylı iade talebi" };
			box.innerHTML = `<h2>Bağlantı</h2><table class="widefat"><tbody>
				<tr><th>HelpNest mağazası</th><td>${esc(st.store_name)}</td></tr>
				<tr><th>İşlem seviyesi</th><td>${esc(lv[st.action_level] || st.action_level)}</td></tr>
				<tr><th>Politika belgesi</th><td>${st.policy_chunks ? st.policy_chunks + " bilgi parçası" : "<strong>Yüklenmedi (gerekli)</strong>"}</td></tr>
				<tr><th>Widget anahtarı</th><td>${st.widget_key ? "<code>" + esc(st.widget_key) + "</code>" : "Politika PDF'i sonrası açılır"}</td></tr>
				<tr><th>WooCommerce REST anahtarı</th><td>${st.rest_key ? "HelpNest'e iletildi" : "Yok"}</td></tr></tbody></table>`;
		} catch (e) { fail(box, e); }
	}

	async function setup() {
		bindSetupForms();
		await setupStatus();
		const w = await panel("api/widget-settings").catch(() => null);
		const wf = $("#helpnest-widget-form");
		if (w && wf) { wf.position.value = w.position; wf.color.value = w.color; wf.greeting.value = w.greeting || ""; }
	}

	async function inbox(el) {
		const list = $(".helpnest-list", el), detail = $(".helpnest-detail", el);
		async function loadList() {
			const d = await panel("api/inbox");
			list.innerHTML = `<table class="widefat striped"><thead><tr><th>Müşteri</th><th>Durum</th><th>Son mesaj</th></tr></thead><tbody>${(d.tickets || []).map((t) =>
				`<tr><td><a href="#${esc(t.id)}" data-t="${esc(t.id)}">${esc(t.customer)}</a></td><td>${esc(statusTr[t.status] || t.status)}</td><td>${esc((t.lastMessage || "").slice(0, 80))}</td></tr>`).join("") || `<tr><td colspan="3">Görüşme yok.</td></tr>`}</tbody></table>`;
		}
		async function loadTicket(id) {
			const t = await panel("api/inbox/" + encodeURIComponent(id));
			const openT = ["AI", "TEMSILCI"].includes(t.state);
			detail.innerHTML = `<h2>${esc(t.customer)}</h2>${t.escalationReason ? `<p><strong>Aktarım nedeni:</strong> ${esc(t.escalationReason)}</p>` : ""}
				<div class="helpnest-msgs">${t.messages.map((m) => `<div class="helpnest-msg-row ${m.sender === "Müşteri" ? "is-customer" : ""}"><strong>${esc(m.sender)}</strong><div>${esc(m.message)}</div></div>`).join("")}</div>
				${openT ? `<form id="hn-reply"><textarea class="large-text" rows="3" required placeholder="Müşteriye yanıt"></textarea><p><button class="button button-primary">Yanıt gönder</button> <button type="button" class="button" id="hn-close">Görüşmeyi kapat</button></p></form>` : "<p>Görüşme kapalı.</p>"}`;
			const f = $("#hn-reply");
			if (f) f.onsubmit = async (ev) => { ev.preventDefault(); await panel(`api/tickets/${encodeURIComponent(id)}/reply`, { method: "POST", data: { message: $("textarea", f).value } }); loadTicket(id); loadList(); };
			const c = $("#hn-close");
			if (c) c.onclick = async () => { await panel(`api/tickets/${encodeURIComponent(id)}/close`, { method: "POST" }); loadTicket(id); loadList(); };
		}
		list.onclick = (ev) => { const a = ev.target.closest("[data-t]"); if (a) { ev.preventDefault(); location.hash = a.dataset.t; loadTicket(a.dataset.t).catch((e) => fail(detail, e)); } };
		await loadList();
		if (location.hash.length > 1) loadTicket(location.hash.slice(1)).catch((e) => fail(detail, e));
	}

	async function train(el) {
		const c = await panel("api/reports/clusters");
		if (!c.available || !c.clusters.length) { el.innerHTML = `<p>${esc(c.reason || "Henüz gruplanacak soru yok.")}</p>`; return; }
		el.innerHTML = c.clusters.map((k, i) => `<div class="card helpnest-card"><h3>${esc(k.title)}</h3><p class="description">${k.size} soru · son 7 gün ${k.last7Days}</p>
			<ul class="ul-disc">${k.examples.map((e) => `<li>${esc(e)}</li>`).join("")}</ul>
			<form data-i="${i}"><input type="text" class="large-text" name="answer" required placeholder="Mağazanın cevabı" /><p><button class="button button-primary">Bilgi bankasına ekle</button> <span class="helpnest-msg"></span></p></form></div>`).join("");
		el.onsubmit = async (ev) => {
			ev.preventDefault();
			const f = ev.target, k = c.clusters[+f.dataset.i];
			try { await panel("api/faqs", { method: "POST", data: { question: k.title, answer: f.answer.value } }); $(".helpnest-msg", f).textContent = "Eklendi."; f.answer.value = ""; }
			catch (e) { $(".helpnest-msg", f).textContent = e.message; }
		};
	}

	async function models(el) {
		const m = await panel("api/models");
		el.innerHTML = `<table class="widefat striped"><thead><tr><th>Model</th><th>Görev</th><th>Sürüm</th><th>Durum</th><th>Doğrulama</th><th>Ölçüm</th></tr></thead><tbody>${m.registry.map((r) => {
			const metrics = r.metrics ? Object.entries(r.metrics).filter(([, v]) => typeof v === "number").slice(0, 3).map(([k, v]) => `${esc(k)}: ${v.toFixed(3)}`).join("; ") : "";
			return `<tr><td>${esc(r.name)}</td><td>${esc(r.task)}</td><td>${esc(r.version)}</td><td>${esc(r.status)}</td><td>${r.verified ? "SHA-256 doğrulandı" : "<strong>" + esc(r.verification) + "</strong>"}</td><td>${metrics || "ölçülmedi"}</td></tr>`;
		}).join("")}</tbody></table>`;
	}

	const map = { helpnest: ["#helpnest-overview", overview], "helpnest-inbox": ["#helpnest-inbox", inbox], "helpnest-train": ["#helpnest-train", train], "helpnest-models": ["#helpnest-models", models] };
	if (cfg.page === "helpnest-setup" && cfg.connected) setup();
	const entry = map[cfg.page];
	if (entry && cfg.connected) { const el = $(entry[0]); if (el) entry[1](el).catch((e) => fail(el, e)); }
})();
