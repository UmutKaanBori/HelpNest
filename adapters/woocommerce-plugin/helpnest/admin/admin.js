/* HelpNest yönetim ekranları. Veriler /wp-json/helpnest/v1/ vekilinden gelir (wp.apiFetch nonce'u kendisi ekler). */
(function () {
	const cfg = window.HelpNestAdmin || {};
	const api = (path, opts = {}) => wp.apiFetch({ path: "/helpnest/v1/" + path, ...opts });
	const panel = (path, opts) => api("panel/" + path.replace(/^\//, ""), opts);
	const $ = (s, r = document) => r.querySelector(s);
	const esc = (v) => String(v == null ? "" : v).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
	const pct = (v) => (v == null ? "—" : "%" + (v * 100).toFixed(1));
	const errText = (e) => (e && (e.message || e.detail)) || (typeof e === "string" ? e : "Bilinmeyen hata");
	const fail = (el, e) => { if (el) el.innerHTML = `<div class="notice notice-error inline"><p>${esc(errText(e))}</p></div>`; };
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
			catch (e) { msg.textContent = errText(e); }
		};
		const pf = $("#helpnest-pdf-form");
		if (pf) pf.onsubmit = async (ev) => {
			ev.preventDefault();
			const msg = $(".helpnest-msg", pf), body = new FormData(pf);
			msg.textContent = "Yükleniyor…";
			try { const r = await api("policy-pdf", { method: "POST", body }); msg.textContent = r.detail || "Yüklendi."; setupStatus(); }
			catch (e) { msg.textContent = errText(e); }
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
			catch (e) { $(".helpnest-msg", f).textContent = errText(e); }
		};
	}

	async function models(el) {
		const m = await panel("api/models");
		el.innerHTML = `<table class="widefat striped"><thead><tr><th>Model</th><th>Görev</th><th>Sürüm</th><th>Durum</th><th>Doğrulama</th><th>Ölçüm</th></tr></thead><tbody>${m.registry.map((r) => {
			const metrics = r.metrics ? Object.entries(r.metrics).filter(([, v]) => typeof v === "number").slice(0, 3).map(([k, v]) => `${esc(k)}: ${v.toFixed(3)}`).join("; ") : "";
			return `<tr><td>${esc(r.name)}</td><td>${esc(r.task)}</td><td>${esc(r.version)}</td><td>${esc(r.status)}</td><td>${r.verified ? "SHA-256 doğrulandı" : "<strong>" + esc(r.verification) + "</strong>"}</td><td>${metrics || "ölçülmedi"}</td></tr>`;
		}).join("")}</tbody></table>`;
		const a = await panel("api/woo-returns/agreement").catch(() => null);
		if (a) el.insertAdjacentHTML("beforeend", `<h2>Görsel iade modeli: gerçek kararlar</h2><p>Son ${a.days} günde model önerisi ile mağaza kararı ${a.decided ? `<strong>%${Math.round(a.rate * 100)}</strong> uyuştu (${a.agree}/${a.decided} talep)` : "henüz karşılaştırılacak karar yok"}. Öneri verilmeyen talep: ${a.withoutSuggestion}.</p>`);
	}


	// ---------- Prompt 03: İade talepleri ----------
	const retStatus = { inceleniyor: "İnceleniyor", onaylandi: "Onaylandı", reddedildi: "Reddedildi", iade_edildi: "İade edildi" };
	const tl = (k) => (Number(k || 0) / 100).toLocaleString("tr-TR", { minimumFractionDigits: 2 }) + " TL";
	function suggestionText(s) {
		if (!s || !s.Status) return "—";
		if (s.Status === "model_yok") return "Model kapsamı dışında (insan incelemesi)";
		if (s.Status === "kapsam_disi") return "Fotoğraf değerlendirilemedi";
		return `${s.Damaged ? "bozuk" : "bozuk değil"}, bozulma %${Math.round(s.RotProbability * 100)}, ürün ${s.ProductMatch ? "eşleşiyor" : "eşleşmiyor"}`;
	}
	// ---------- Prompt 04: kötüye kullanım uyarıları (yalnızca bilgi, karar sizde) ----------
	function precisionText(p) {
		const rated = (p || []).filter((x) => x.rated > 0);
		if (!rated.length) return "";
		return `<p class="description">Uyarı geri bildirimleriniz: ${rated.map((x) => `${esc(x.kind)} ${x.useful}/${x.rated} yerindeydi`).join("; ")}.</p>`;
	}
	function alertsBox(r) {
		if (!r.alerts || !r.alerts.length) return "";
		const img = (rid, n, t) => `<img alt="Talep ${rid} fotoğraf ${n}" style="max-width:150px;max-height:150px;margin:4px;border:1px solid #c3c4c7" src="${cfg.restPhoto}${rid}/${n}?t=${encodeURIComponent(t)}&_wpnonce=${cfg.restNonce}">`;
		const items = r.alerts.map((a) => {
			const mine = (r.photos || []).find((p) => a.detail && p.n === a.detail.photo);
			const pair = a.otherToken && mine ? `<div>${img(r.id, mine.n, mine.token)}${img(a.detail.otherReturnId, a.detail.otherPhoto, a.otherToken)}</div>` : "";
			const fb = a.feedback === null || a.feedback === undefined
				? `<button class="button button-small" data-fb="1" data-alert="${a.id}">Bu uyarı yerindeydi</button> <button class="button button-small" data-fb="0" data-alert="${a.id}">Yersizdi</button>`
				: `<span class="description">Geri bildiriminiz: ${a.feedback ? "yerindeydi" : "yersizdi"}</span>`;
			return `<li>${esc(a.message)}${pair}<p>${fb}</p></li>`;
		}).join("");
		return `<div class="notice notice-warning inline" id="hn-alerts"><h3>Dikkat: incelemenizi öneririz</h3><ul class="ul-disc">${items}</ul>
			<p class="description">Bu uyarılar karar değildir; talep durumunu değiştirmez ve müşteriye gösterilmez. Kararı siz verirsiniz.</p></div>`;
	}
	async function returns(el) {
		const list = $(".helpnest-list", el), detail = $(".helpnest-detail", el);
		async function loadList() {
			const d = await panel("api/woo-returns");
			const a = d.agreement;
			list.innerHTML = `<p class="description">Son ${a.days} gün: model önerisi ile kararınız ${a.decided ? `%${Math.round(a.rate * 100)} uyuştu (${a.agree}/${a.decided})` : "henüz karşılaştırılacak karar yok"}.</p>
				<table class="widefat striped"><thead><tr><th>Sipariş</th><th>Ürün</th><th>Tutar</th><th>Model önerisi</th><th>Durum</th></tr></thead><tbody>${(d.returns || []).map((r) => {
					const s = JSON.parse(r.suggestion || "{}");
					const flag = r.alertCount > 0 ? ` <span class="helpnest-badge" style="background:#fcf0e3;color:#8a4b00;border-radius:3px;padding:1px 6px">İncelemenizi öneririz</span>` : "";
					return `<tr><td><a href="#${r.id}" data-r="${r.id}">#${esc(r.orderNumber)}</a>${flag}</td><td>${esc(r.productName)} × ${r.quantity}</td><td>${tl(r.lineTotalKurus)}</td><td>${esc(suggestionText(s))}</td><td>${esc(retStatus[r.status] || r.status)}${r.autoApproved ? " · Yapay zekâ onayladı" : ""}</td></tr>`;
				}).join("") || `<tr><td colspan="5">İade talebi yok.</td></tr>`}</tbody></table>${precisionText(d.alertPrecision)}`;
		}
		async function loadDetail(id) {
			const r = await panel("api/woo-returns/" + id);
			const s = r.suggestion || {};
			const photos = (r.photos || []).map((p) => `<a href="${cfg.restPhoto}${r.id}/${p.n}?t=${encodeURIComponent(p.token)}&_wpnonce=${cfg.restNonce}" target="_blank" rel="noopener"><img alt="İade fotoğrafı ${p.n}" style="max-width:180px;max-height:180px;margin:4px;border:1px solid #c3c4c7" src="${cfg.restPhoto}${r.id}/${p.n}?t=${encodeURIComponent(p.token)}&_wpnonce=${cfg.restNonce}"></a>`).join("");
			const open = r.status === "inceleniyor";
			detail.innerHTML = `<h2>#${esc(r.orderNumber)} · ${esc(r.productName)} × ${r.quantity}</h2>
				<p><strong>Neden:</strong> ${esc(r.reasonTr)}${r.description ? " — " + esc(r.description) : ""} · <strong>Tutar:</strong> ${tl(r.lineTotalKurus)} · <strong>Durum:</strong> ${esc(r.statusTr)}${r.autoApproved ? " · Yapay zekâ onayladı" : ""}</p>
				${alertsBox(r)}
				<div>${photos || (r.photosDeleted ? "<p>Fotoğraflar saklama süresi dolduğu için silindi.</p>" : "")}</div>
				<h3>Model önerisi</h3><p>${esc(suggestionText(s))}${s.ModelVersion ? ` <span class="description">(model ${esc(s.ModelVersion)})</span>` : ""}</p>
				<ul class="ul-disc">${(s.Reasons || []).map((x) => `<li>${esc(x)}</li>`).join("")}</ul>
				${r.policy ? `<h3>Politika</h3><blockquote>${esc(r.policy.sentence)}</blockquote><p class="description">Kaynak: ${esc(r.policy.source || "politika belgesi")}</p>` : ""}
				${open ? `<form id="hn-decide"><p><label><input type="checkbox" name="notify" checked> Müşteriye WooCommerce e-postasıyla bildir</label></p>
					<p><textarea name="reason" class="large-text" rows="2" placeholder="Gerekçe (ret için zorunlu, müşteriye gösterilir)"></textarea></p>
					<p><button class="button button-primary" data-a="approve">Onayla</button> <button class="button" data-a="reject">Reddet</button> <span class="helpnest-msg"></span></p></form>`
					: r.status === "onaylandi" ? `<p><a class="button button-primary" href="${cfg.orderEdit}${r.orderId}" target="_blank" rel="noopener">WooCommerce'te iadeyi yap</a></p><p class="description">Tutarı WooCommerce sipariş ekranındaki İade düğmesinde siz girersiniz. İade kaydı oluşunca talep kendiliğinden "İade edildi" olur.</p>`
					: r.decisionReason ? `<p><strong>Gerekçe:</strong> ${esc(r.decisionReason)}</p>` : ""}`;
			const al = $("#hn-alerts");
			if (al) al.onclick = async (ev) => {
				const b = ev.target.closest("[data-fb]"); if (!b) return;
				ev.preventDefault();
				try { await panel(`api/woo-returns/${id}/alerts/${b.dataset.alert}/feedback`, { method: "POST", data: { useful: b.dataset.fb === "1" } }); await loadDetail(id); }
				catch (e) { b.parentElement.textContent = errText(e); }
			};
			const f = $("#hn-decide");
			if (f) f.onclick = async (ev) => {
				const b = ev.target.closest("[data-a]"); if (!b) return;
				ev.preventDefault();
				const msg = $(".helpnest-msg", f);
				try {
					await panel(`api/woo-returns/${id}/${b.dataset.a}`, { method: "POST", data: { reason: f.reason.value, notify: f.notify.checked } });
					await loadDetail(id); await loadList();
				} catch (e) { msg.textContent = errText(e); }
			};
		}
		list.onclick = (ev) => { const a = ev.target.closest("[data-r]"); if (a) { ev.preventDefault(); location.hash = a.dataset.r; loadDetail(a.dataset.r).catch((e) => fail(detail, e)); } };
		await loadList();
		if (/^#\d+$/.test(location.hash)) loadDetail(location.hash.slice(1)).catch((e) => fail(detail, e));
	}

	async function productClasses() {
		const el = $("#helpnest-classes"); if (!el) return;
		try {
			const d = await panel("api/woo-returns/product-classes");
			const opts = (sel) => `<option value="">— kapsam dışı —</option>` + d.classes.map((c) => `<option value="${c.key}" ${c.key === sel ? "selected" : ""}>${esc(c.name)}</option>`).join("");
			el.innerHTML = `<form id="hn-classes"><table class="widefat striped"><thead><tr><th>Ürün</th><th>Model sınıfı</th><th>Durum</th></tr></thead><tbody>${d.products.map((p) =>
				`<tr><td>${esc(p.name)}</td><td><select data-id="${p.id}" data-name="${esc(p.name)}">${opts(p.confirmed || p.suggested)}</select></td><td>${p.confirmed ? "onaylı" : p.suggested ? "öneri (kaydedince onaylanır)" : "eşleşme yok"}</td></tr>`).join("")}</tbody></table>
				<p><button class="button" type="submit">Eşleştirmeyi kaydet</button> <span class="helpnest-msg"></span></p></form>`;
			$("#hn-classes").onsubmit = async (ev) => {
				ev.preventDefault();
				const items = [...el.querySelectorAll("select[data-id]")].map((s) => ({ product_id: +s.dataset.id, product_name: s.dataset.name, class_key: s.value }));
				const msg = $("#hn-classes .helpnest-msg");
				try { await panel("api/woo-returns/product-classes", { method: "PUT", data: { items } }); msg.textContent = "Kaydedildi."; productClasses(); }
				catch (e) { msg.textContent = errText(e); }
			};
		} catch (e) { fail(el, e); }
	}

	// ---------- Prompt 05: Siteyi öğren ----------
	const learnStatus = { ogrenildi: "öğrenildi", haric: "hariç", noindex: "noindex (alınmadı)", urun: "ürün dizininde", bos: "metin yok", bekliyor: "eşzamanlama bekliyor" };
	const kindTr = { page: "Sayfa", post: "Yazı", product: "Ürün" };
	const testSamples = ["Kargo ücreti ne kadar?", "Kargo kaç günde gelir?", "Hangi ilçelere teslimat yapıyorsunuz?", "Evde yoksam ne olur?", "İade süresi kaç gün?", "Ürün ezik gelirse ne yapmalıyım?",
		"Hangi ödeme yöntemleri var?", "Fatura alabilir miyim?", "En az sipariş tutarı var mı?", "Ürünleri nasıl paketliyorsunuz?", "Size nasıl ulaşabilirim?", "Müşteri hizmetleri saat kaçta açık?"];
	async function learn() {
		const el = $("#helpnest-learn"); if (!el) return;
		const d = await panel("api/site-knowledge");
		const pages = d.pages || [];
		el.innerHTML = `
			<p><button class="button button-primary" id="hn-learn-run">Siteyi öğren</button> <span class="helpnest-msg" id="hn-learn-msg">${d.lastFullSync ? "Son tam eşzamanlama: " + esc(d.lastFullSync) + " (UTC)" : "Henüz eşzamanlanmadı."}</span></p>
			${d.coverage && pages.length ? `<p><strong>Kapsam:</strong> ${esc(d.coverage.text)}</p>` : ""}
			${(d.conflicts || []).map((c) => `<div class="notice notice-warning inline"><p><strong>Çelişki (${esc(c.topic)}):</strong> PDF'te ${esc(c.pdfValue)}, <a href="${esc(c.url)}" target="_blank" rel="noopener">${esc(c.pageTitle)}</a> sayfasında ${esc(c.siteValue)}. Asistan bu konuda cevap vermiyor, müşteriyi temsilciye aktarıyor. Belgelerden birini düzeltin.</p><p class="description">PDF: “${esc(c.pdfSentence)}” · Site: “${esc(c.siteSentence)}”</p></div>`).join("")}
			<table class="widefat striped" id="hn-learn-pages"><thead><tr><th>Başlık</th><th>Tür</th><th>Durum</th><th>Parça</th><th>Son eşzamanlama</th><th></th></tr></thead><tbody>
			${pages.map((p) => `<tr><td><a href="${esc(p.url)}" target="_blank" rel="noopener">${esc(p.title)}</a>${p.droppedInstruction ? ` <span class="description">(${p.droppedInstruction} talimat cümlesi alınmadı)</span>` : ""}${p.droppedPrice ? ` <span class="description">(${p.droppedPrice} fiyat/stok cümlesi alınmadı)</span>` : ""}</td><td>${esc(kindTr[p.kind] || p.kind)}</td><td>${esc(learnStatus[p.status] || p.status)}</td><td>${p.chunks}</td><td>${esc(p.syncedAt)}</td>
				<td><button class="button button-small" data-key="${esc(p.key)}" data-ex="${p.excluded ? 0 : 1}">${p.excluded ? "Dahil et" : "Hariç tut"}</button></td></tr>`).join("") || `<tr><td colspan="6">Henüz öğrenilen sayfa yok. "Siteyi öğren" düğmesine basın.</td></tr>`}
			</tbody></table>
			<h3>Asistanı sına</h3>
			<p class="description">Soru, müşterinin kullandığı sohbetle aynı yoldan cevaplanır (giriş yapmamış müşteri olarak). Denemeler soru kayıtlarına yazılmaz.</p>
			<form id="hn-learn-test"><input type="text" name="q" class="regular-text" maxlength="500" placeholder="Örn. Pazar günü teslimat var mı?" required /> <button class="button" type="submit">Sor</button> <button class="button" type="button" id="hn-learn-batch">Örnek soruları dene</button></form>
			<p id="hn-learn-samples">${testSamples.map((q) => `<button type="button" class="button button-small" data-q="${esc(q)}">${esc(q)}</button>`).join(" ")}</p>
			<div id="hn-learn-answer" aria-live="polite"></div>`;
		$("#hn-learn-run").onclick = async (ev) => {
			ev.preventDefault(); const b = ev.target, msg = $("#hn-learn-msg"); b.disabled = true; msg.textContent = "Gönderiliyor…";
			try { const r = await api("learn", { method: "POST" }); msg.textContent = `${r.total} sayfa; ${r.sent} gönderildi, ${r.unchanged} değişmemiş, ${r.excluded} hariç.`; setTimeout(() => learn().catch((e) => fail(el, e)), 800); }
			catch (e) { msg.textContent = errText(e); b.disabled = false; }
		};
		$("#hn-learn-pages").onclick = async (ev) => {
			const b = ev.target.closest("[data-key]"); if (!b) return;
			ev.preventDefault(); b.disabled = true;
			try { await panel("api/site-knowledge/exclude", { method: "PUT", data: { key: b.dataset.key, excluded: b.dataset.ex === "1" } }); if (b.dataset.ex === "0") await api("learn", { method: "POST" }); await learn(); }
			catch (e) { b.parentElement.textContent = errText(e); }
		};
		const ask = (question) => panel("api/site-knowledge/test", { method: "POST", data: { question } });
		const sourceLine = (r) => {
			const seen = new Set(), list = (r.sources || []).filter((s) => { const k = s.title + s.url; if (seen.has(k)) return false; seen.add(k); return true; });
			return list.length
				? "Kaynak: " + list.map((s) => s.url ? `<a href="${esc(s.url)}" target="_blank" rel="noopener">${esc(s.title)} →</a>` : esc(s.title)).join(" · ")
				: r.category ? "Cevaplayan: " + esc(r.category) : "";
		};
		const answerHtml = (r) => r.answered
			? `<blockquote>${esc(r.text).replace(/\n/g, "<br>")}</blockquote><p class="description">${sourceLine(r)}</p>`
			: `<div class="notice notice-warning inline"><p><strong>Asistan bu soruyu cevaplayamadı.</strong> Müşteri şunu görür: “${esc(r.text)}”</p><p class="description">Neden: ${esc(r.reason)}. Cevabı bir sayfaya yazıp "Siteyi öğren"e basın ya da HelpNest panelindeki sık sorulan sorulara ekleyin.</p></div>`;
		const runOne = async (question) => {
			const out = $("#hn-learn-answer"); out.textContent = "Soruluyor…";
			try { out.innerHTML = `<p><strong>${esc(question)}</strong></p>` + answerHtml(await ask(question)); } catch (e) { out.textContent = errText(e); }
		};
		$("#hn-learn-test").onsubmit = (ev) => { ev.preventDefault(); const q = ev.target.q.value.trim(); if (q) runOne(q); };
		$("#hn-learn-samples").onclick = (ev) => { const b = ev.target.closest("[data-q]"); if (!b) return; ev.preventDefault(); $("#hn-learn-test").q.value = b.dataset.q; runOne(b.dataset.q); };
		$("#hn-learn-batch").onclick = async (ev) => {
			ev.preventDefault(); const b = ev.target, out = $("#hn-learn-answer"); b.disabled = true;
			out.innerHTML = `<p id="hn-learn-sum">Deneniyor…</p><table class="widefat striped"><thead><tr><th>Soru</th><th>Durum</th><th>Müşterinin göreceği cevap</th></tr></thead><tbody></tbody></table>`;
			const body = out.querySelector("tbody"), sum = $("#hn-learn-sum"); let ok = 0, failed = 0;
			for (const q of testSamples) {
				let r; try { r = await ask(q); } catch (e) { r = { error: errText(e) }; }
				if (!body.isConnected) return;
				if (r.error) failed++; else if (r.answered) ok++;
				body.insertAdjacentHTML("beforeend", `<tr><td>${esc(q)}</td><td>${r.error ? "Hata" : r.answered ? "Cevaplandı" : "Cevap yok"}</td><td>${esc(r.error || r.text).replace(/\n/g, "<br>")}${r.answered && sourceLine(r) ? `<br><span class="description">${sourceLine(r)}</span>` : ""}</td></tr>`);
			}
			sum.textContent = `${testSamples.length} sorudan ${ok} tanesi cevaplandı${failed ? `, ${failed} soruda hata oluştu` : ""}. Cevapların doğruluğunu sizin okumanız gerekir.`;
			b.disabled = false;
		};
	}

	// ---------- Prompt 06–07: İçgörüler ----------
	const trNum = (v, d = 1) => Number(v).toLocaleString("tr-TR", { maximumFractionDigits: d });
	const empty = (reason) => `<div class="notice notice-info inline"><p>${esc(reason || "Veri yetersiz.")}</p></div>`;
	async function insights(el) {
		const sampleOn = sessionStorage.getItem("hn_sample") === "1";
		const [d, r, m] = await Promise.all([panel("api/insights?sample=" + (sampleOn ? 1 : 0)), panel("api/recommend/report"), panel("api/recommend/models")]);
		const ex = r.experiment || {}, sh = ex.shown || {}, ho = ex.holdout || {};
		const rate = (g) => g.sessions ? `%${(g.cartRate * 100).toFixed(1)} (${g.cartedSessions}/${g.sessions} oturum; %95 aralık %${(g.ci[0] * 100).toFixed(1)}–%${(g.ci[1] * 100).toFixed(1)})` : "veri yok";
		const kinds = { sohbet_sepet: "Doğrudan sohbetten eklenen", oneri_kabul: "Öneri kabul edilen" };
		const q = d.questions, rv = d.reviews, dm = d.demand;

		const questions = q.data ? `${q.state !== "tamam" ? empty(q.reason) : ""}
			${(q.data.signals || []).map((s) => `<div class="notice notice-warning inline"><p><strong>${esc(s.text)}</strong></p>
				<p class="description">Dayandığı sayılar: son 8 hafta ortalaması ${trNum(s.baseline)}, bu hafta ${s.current}; Poisson olasılığı ${s.p < 0.001 ? "< 0,001" : trNum(s.p, 3)}.</p>
				${s.needsTeaching ? `<p><a class="button" href="admin.php?page=helpnest-train">Bunu asistana öğretin</a> <span class="description">Bu konudaki soruların %${Math.round(s.unansweredRate * 100)}'i cevapsız kalıyor.</span></p>` : ""}</div>`).join("") || (q.state === "tamam" ? "<p>Bu hafta olağandışı bir artış yok.</p>" : "")}
			<table class="widefat striped"><thead><tr><th>Konu</th><th>Son 7 gün</th><th>8 hafta ort.</th><th>Örnek sorular</th><th>Cevaplanma</th><th></th></tr></thead><tbody>
			${(q.data.clusters || []).map((c) => `<tr><td><strong>${esc(c.name)}</strong></td><td>${c.last7}</td><td>${trNum(c.baseline)}</td><td>${(c.examples || []).map((e) => `“${esc(e)}”`).join("<br>")}</td><td class="description">${esc(c.answeredChange)}</td>
				<td>${sampleOn ? "" : `<button class="button button-small" data-rename="${c.id}" data-name="${esc(c.name)}">Adı değiştir</button>`}</td></tr>`).join("")}</tbody></table>
			${q.data.proposal ? `<div class="notice notice-info inline"><p>Hiçbir konuya uymayan ${q.data.proposal.size} yeni mesaj benzer: <strong>${esc(q.data.proposal.name)}</strong> adlı yeni bir konu ekleyelim mi? <button class="button button-small" id="hn-accept-cluster">Konuyu ekle</button></p></div>` : ""}
			<p class="description">${esc(q.data.method.note)} Küme merkezleri sabittir; konular haftadan haftaya kaymaz.</p>` : empty(q.reason);

		const reviews = rv.data ? `<p class="description">Son 30 günde ${rv.data.total} yorum. Model: ${esc(rv.data.model.type)} (${esc(rv.data.model.version)}).</p>
			<ul class="ul-disc">${rv.data.products.map((p) => `<li${p.combined ? ' style="font-weight:600"' : ""}>${esc(p.sentence)}
				<details><summary class="description">Örnek olumsuz yorumlar</summary>${(p.examples || []).map((e) => `<blockquote>${esc(e.text)}<br><span class="description">Konu: ${esc((e.topics || []).join(", ") || "—")}</span></blockquote>`).join("") || "<p class='description'>Olumsuz yorum yok.</p>"}</details></li>`).join("")}</ul>` : empty(rv.reason);

		const demand = dm.data ? `<p class="description">Tahmin tarihi: ${esc(dm.data.tomorrow)} ve sonraki 6 gün (son veri ${esc(dm.data.origin)}). Model: ${esc(dm.data.model.name)} ${esc(dm.data.model.version)}. ${esc(dm.data.note)}</p>
			${(dm.data.overstock || []).map((w) => `<div class="notice notice-warning inline"><p>${esc(w)}</p></div>`).join("")}
			<table class="widefat striped"><thead><tr><th>Ürün</th><th>Yarın</th><th>Bu hafta (7 gün)</th><th>Stok</th><th>Yöntem</th></tr></thead><tbody>
			${dm.data.products.map((p) => `<tr><td>${esc(p.name)}</td><td>${trNum(p.tomorrow.low, 0)}–${trNum(p.tomorrow.high, 0)} ${esc(p.unit)} <span class="description">(en olası ${trNum(p.tomorrow.mean, 0)})</span></td>
				<td>${trNum(p.week.low, 0)}–${trNum(p.week.high, 0)} ${esc(p.unit)} <span class="description">(en olası ${trNum(p.week.mean, 0)})</span></td><td>${p.stock == null ? "—" : trNum(p.stock, 0) + " " + esc(p.unit)}</td>
				<td class="description">${p.method === "hgb" ? "model" : p.method === "naif" ? "geçen hafta" : "4 hafta ort."}</td></tr>`).join("")}</tbody></table>
			${dm.reason ? `<p class="description">${esc(dm.reason)}</p>` : ""}` : empty(dm.reason);

		el.innerHTML = `
			<label><input type="checkbox" id="hn-sample" ${sampleOn ? "checked" : ""}> Örnek (sentetik) veriyle göster</label>
			${d.label ? `<div class="notice notice-warning inline"><p><strong>Örnek veri.</strong> ${esc(d.label)}</p></div>` : ""}
			<div class="card helpnest-card" id="hn-summary"><h2>Haftalık özet</h2><ul class="ul-disc">${(d.summary || []).map((x) => `<li>${esc(x)}</li>`).join("") || "<li>Henüz özetlenecek veri yok.</li>"}</ul>
				<p class="description">Cümleler ölçülen sayılardan kural tabanlı şablonlarla üretilir; dil modeli kullanılmaz. Hiçbir içgörü fiyat, stok ya da kampanyayı değiştirmez; karar sizindir.</p></div>
			<div class="card helpnest-card" id="hn-q"><h2>Sorular</h2>${questions}</div>
			<div class="card helpnest-card" id="hn-r"><h2>Yorumlar</h2>${reviews}</div>
			<div class="card helpnest-card" id="hn-d"><h2>Talep</h2>${demand}</div>
			<div class="card helpnest-card" id="hn-attr"><h2>Asistanın satışa katkısı (${esc(r.month)})</h2>
			<p><strong>Bu ay asistan önerisinden ya da sohbetten sonra alınan ürünler: ${r.items} kalem, ${tl(r.totalKurus)}</strong></p>
			<ul class="ul-disc">${Object.entries(r.byKind || {}).map(([k, v]) => `<li>${esc(kinds[k] || k)}: ${v.items} kalem, ${tl(v.totalKurus)}</li>`).join("") || "<li>Henüz eşleşen sipariş yok.</li>"}</ul>
			<p class="description"><strong>${esc(r.note)}</strong></p></div>
			<div class="card helpnest-card"><h2>Öneriler</h2>
			<form id="hn-rec"><p><label><input type="checkbox" name="enabled" ${r.settings.enabled ? "checked" : ""}> Sohbette "birlikte alınan" önerisi yap (sepete eklemeden sonra en fazla bir öneri, müşteri onayıyla)</label></p>
			<p><label><input type="checkbox" name="holdout" ${r.settings.holdoutPct ? "checked" : ""}> Bekletme grubu: oturumların %10'una öneri gösterme (gerçek etkiyi ölçmek için)</label></p>
			<p><button class="button" type="submit">Kaydet</button> <span class="helpnest-msg"></span></p></form>
			<h3>Deney</h3><p>Sohbetten sepete ekleme oranı — öneri gösterilen: ${rate(sh)}; bekletme grubu: ${rate(ho)}.</p><p class="description">${esc(ex.note || "")}</p>
			<h3>Model</h3><p>Genel model: ${m.global ? esc(m.global.version) : "yok"}. ${(m.store || []).map((x) => `${esc(x.version)} → ${esc(x.status)}`).join(", ") || "Mağaza siparişleriyle henüz eğitilmedi."}</p>
			<p><button class="button" id="hn-retrain" ${m.python ? "" : "disabled"}>Siparişlerle yeniden eğit</button> <span class="helpnest-msg" id="hn-retrain-msg">${m.training ? esc(m.training.state + (m.training.result ? ": " + m.training.result : "") + (m.training.error ? ": " + m.training.error : "")) : ""}</span></p>
			<p class="description">Yeni model önce gölgede değerlendirilir; son iki ayın siparişlerinde eskisinden kötüyse (ya da değerlendirme verisi azsa) etkinleşmez. Eğitimde yalnızca sipariş tarihi ve ürün kimlikleri kullanılır.</p></div>`;
		$("#hn-sample").onchange = (ev) => { sessionStorage.setItem("hn_sample", ev.target.checked ? "1" : "0"); insights(el).catch((e) => fail(el, e)); };
		el.querySelectorAll("[data-rename]").forEach((b) => b.onclick = async () => {
			const name = window.prompt("Konu adı", b.dataset.name); if (!name) return;
			try { await panel(`api/insights/clusters/${b.dataset.rename}/rename`, { method: "POST", data: { name } }); await insights(el); } catch (e) { alert(errText(e)); }
		});
		const acc = $("#hn-accept-cluster"); if (acc) acc.onclick = async () => { try { await panel("api/insights/clusters/accept-proposal", { method: "POST", data: {} }); await insights(el); } catch (e) { alert(errText(e)); } };
		$("#hn-rec").onsubmit = async (ev) => {
			ev.preventDefault(); const f = ev.target, msg = $(".helpnest-msg", f);
			try { await panel("api/recommend/settings", { method: "PUT", data: { enabled: f.enabled.checked, holdoutPct: f.holdout.checked ? 10 : 0 } }); msg.textContent = "Kaydedildi."; }
			catch (e) { msg.textContent = errText(e); }
		};
		$("#hn-retrain").onclick = async (ev) => {
			ev.preventDefault();
			try { await panel("api/recommend/retrain", { method: "POST" }); $("#hn-retrain-msg").textContent = "Eğitim başladı…"; }
			catch (e) { $("#hn-retrain-msg").textContent = errText(e); }
		};
	}

	const map = { helpnest: ["#helpnest-overview", overview], "helpnest-insights": ["#helpnest-insights", insights], "helpnest-inbox": ["#helpnest-inbox", inbox], "helpnest-train": ["#helpnest-train", train], "helpnest-models": ["#helpnest-models", models], "helpnest-returns": ["#helpnest-returns", returns] };
	if (cfg.page === "helpnest-setup" && cfg.connected) { setup(); productClasses(); learn().catch((e) => fail($("#helpnest-learn"), e)); }
	const entry = map[cfg.page];
	if (entry && cfg.connected) { const el = $(entry[0]); if (el) entry[1](el).catch((e) => fail(el, e)); }
})();
