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

	// ---------- Ortak: tarih, sayfalama, sekmeler ----------
	const PAGE = 20;
	const toDate = (s) => { if (!s) return null; const t = String(s); const d = new Date(t.replace(" ", "T") + (/[zZ]$|[+-]\d\d:?\d\d$/.test(t) ? "" : "Z")); return isNaN(d) ? null : d; };
	const dt = (s) => { const d = toDate(s); return d ? d.toLocaleString("tr-TR", { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" }) : "—"; };
	const day = (s) => { const d = toDate(s); return d ? d.toLocaleDateString("tr-TR", { day: "2-digit", month: "short" }) : ""; };
	const mins = (m) => (m < 60 ? Math.round(m) + " dk" : m < 1440 ? Math.floor(m / 60) + " sa " + Math.round(m % 60) + " dk" : Math.floor(m / 1440) + " gün");
	const ago = (s) => { const d = toDate(s); if (!d) return ""; const m = (Date.now() - d.getTime()) / 60000; return m < 1 ? "az önce" : mins(m) + " önce"; };
	const short = (s, n) => { s = String(s || ""); return s.length > n ? s.slice(0, n - 1) + "…" : s; };
	const page = (arr, p) => arr.slice((p - 1) * PAGE, p * PAGE);
	function pager(total, p) {
		const pages = Math.max(1, Math.ceil(total / PAGE));
		if (pages <= 1) return total ? `<p class="description helpnest-count">${total} kayıt</p>` : "";
		return `<div class="helpnest-pager"><span class="description">${total} kayıt · sayfa ${p} / ${pages}</span>
			<button type="button" class="button" data-page="1" ${p <= 1 ? "disabled" : ""} aria-label="İlk sayfa">«</button>
			<button type="button" class="button" data-page="${p - 1}" ${p <= 1 ? "disabled" : ""}>‹ Önceki</button>
			<button type="button" class="button" data-page="${p + 1}" ${p >= pages ? "disabled" : ""}>Sonraki ›</button>
			<button type="button" class="button" data-page="${pages}" ${p >= pages ? "disabled" : ""} aria-label="Son sayfa">»</button></div>`;
	}
	const tabs = (defs, current, counts, total) => `<div class="helpnest-tabs" role="tablist">${defs.map(([k, label]) =>
		`<button type="button" role="tab" class="helpnest-tab ${k === current ? "is-current" : ""}" aria-selected="${k === current}" data-tab="${k}">${esc(label)} <span class="count">${k ? counts[k] || 0 : total}</span></button>`).join("")}</div>`;
	const badge = (cls, text) => `<span class="helpnest-badge is-${esc(cls)}">${esc(text)}</span>`;
	const tl = (k) => (Number(k || 0) / 100).toLocaleString("tr-TR", { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + " TL";
	const iso = (d) => d.toISOString().slice(0, 10);

	// ---------- Genel bakış: satış, asistanın katkısı, destek ----------
	function salesChart(daily) {
		if (!daily || !daily.length) return "";
		const max = Math.max(1, ...daily.map((d) => d.revenueKurus)), w = 100 / daily.length;
		const bars = daily.map((d, i) => {
			const h = Math.round((d.revenueKurus / max) * 92);
			return `<rect x="${(i * w + w * 0.12).toFixed(2)}" y="${100 - h}" width="${(w * 0.76).toFixed(2)}" height="${h}" rx="0.4"><title>${esc(day(d.date + " 00:00:00"))}: ${tl(d.revenueKurus)} · ${d.orders} sipariş</title></rect>`;
		}).join("");
		const lbl = (i) => esc(day(daily[i].date + " 00:00:00"));
		return `<svg class="helpnest-chart" viewBox="0 0 100 100" preserveAspectRatio="none" role="img" aria-label="Günlük ciro">${bars}</svg>
			<div class="helpnest-chart-axis"><span>${lbl(0)}</span><span>${lbl(Math.floor(daily.length / 2))}</span><span>${lbl(daily.length - 1)}</span></div>`;
	}

	async function overview(el) {
		const range = [7, 30, 90].includes(+sessionStorage.getItem("hn_range")) ? +sessionStorage.getItem("hn_range") : 30;
		const end = new Date(), start = new Date(Date.now() - (range - 1) * 864e5), today = iso(end);
		const [st, rep, waiting, sales, todayRep] = await Promise.all([
			api("status"), panel(`api/reports?from=${iso(start)}&to=${today}`), panel("api/inbox?status=waiting"),
			panel(`api/sales/summary?from=${iso(start)}&to=${today}`).catch((e) => ({ error: errText(e) })),
			panel(`api/reports?from=${today}&to=${today}`).catch(() => null),
		]);
		const n = (v) => (v == null ? "0" : String(v));
		const a = sales.assistant || {};
		const statusLine = sales.error ? "" : [
			sales.pending ? `${sales.pending} ödeme bekleyen` : "", sales.cancelledOrFailed ? `${sales.cancelledOrFailed} iptal/başarısız` : "",
			sales.refundedOrders ? `${sales.refundedOrders} iade edilmiş` : "",
		].filter(Boolean).join(" · ");
		const salesHtml = sales.error
			? `<div class="notice notice-warning inline"><p>Satış verisi alınamadı: ${esc(sales.error)}</p></div>`
			: `<div class="helpnest-kpis">
					<div class="card"><span>Ciro</span><strong>${tl(sales.revenueKurus)}</strong><small>ödenmiş ve hazırlanan siparişler</small></div>
					<div class="card"><span>Sipariş</span><strong>${n(sales.orders)}</strong><small>${esc(statusLine || "iptal ve iade yok")}</small></div>
					<div class="card"><span>Ortalama sepet</span><strong>${tl(sales.averageKurus)}</strong></div>
					<div class="card is-accent"><span>Asistanın katkısı</span><strong>${tl(a.revenueKurus)}</strong><small>cironun ${pct(a.share)} · ${n(a.orders)} sipariş</small></div>
				</div>
				${sales.synthetic ? `<div class="notice notice-info inline"><p>Bu dönemde <strong>örnek (sentetik)</strong> siparişler var; sayılar gerçek satışı göstermez.</p></div>` : ""}
				<div class="helpnest-grid">
					<div class="card helpnest-card"><h2>Günlük ciro</h2>${sales.orders ? salesChart(sales.daily) : "<p>Bu dönemde sipariş yok.</p>"}</div>
					<div class="card helpnest-card"><h2>En çok satanlar</h2>
						<table class="widefat striped"><thead><tr><th>Ürün</th><th>Adet</th><th>Ciro</th></tr></thead><tbody>
						${(sales.topProducts || []).map((p) => `<tr><td>${esc(p.name)}</td><td>${Number(p.quantity).toLocaleString("tr-TR")}</td><td>${tl(p.revenueKurus)}</td></tr>`).join("") || `<tr><td colspan="3">Satış yok.</td></tr>`}
						</tbody></table></div>
				</div>
				<div class="card helpnest-card"><h2>Asistanın satışa katkısı</h2>
					<p><strong>${tl(a.revenueKurus)}</strong> · ${n(a.orders)} sipariş, ${n(a.items)} kalem</p>
					<ul class="ul-disc"><li>Sohbette "Sepete ekle" ile eklenen ürünler: ${tl(a.fromChat)}</li><li>Asistanın önerisi kabul edilen ürünler: ${tl(a.fromSuggestion)}</li></ul>
					<p class="description">Nasıl sayılır: müşteri sohbette bir ürünü sepete eklediğinde ürün ve görüşme HelpNest veritabanına yazılır. Aynı ürün 7 gün içinde o müşterinin (misafirse aynı tarayıcının) siparişinde yer alırsa kalem asistanın katkısına girer. Siparişler WooCommerce'ten her açılışta yeniden okunur. ${esc(a.note || "")}</p>
				</div>`;
		el.innerHTML = `
			<div class="helpnest-toolbar"><span class="description">Dönem: ${esc(day(iso(start) + " 00:00:00"))} – ${esc(day(today + " 00:00:00"))}</span>
				${[7, 30, 90].map((d) => `<button type="button" class="button ${d === range ? "button-primary" : ""}" data-range="${d}">Son ${d} gün</button>`).join(" ")}</div>
			${st.policy_chunks ? "" : `<div class="notice notice-warning inline"><p><strong>Kurulum eksik:</strong> politika PDF'inizi <a href="admin.php?page=helpnest-setup">Kurulum</a> ekranından yükleyin. Widget anahtarı bu adımdan sonra açılır.</p></div>`}
			<h2>Satış</h2>${salesHtml}
			<h2>Destek</h2>
			<div class="helpnest-kpis">
				<div class="card"><span>Bugün görüşme</span><strong>${n(todayRep && todayRep.conversations)}</strong></div>
				<div class="card"><span>Dönemde görüşme</span><strong>${n(rep.conversations)}</strong></div>
				<div class="card"><span>Asistanın tek başına çözdüğü</span><strong>${rep.empty ? "—" : pct(rep.aiOnlyRate)}</strong></div>
				<div class="card"><span>Temsilciye aktarılan</span><strong>${rep.empty ? "—" : pct(rep.handoffRate)}</strong><small>${rep.medianFirstReplySeconds != null ? "ilk yanıt (ortanca) " + Math.round(rep.medianFirstReplySeconds) + " sn" : ""}</small></div>
			</div>
			<div class="helpnest-grid">
				<div class="card helpnest-card"><h2>Temsilci bekleyenler</h2>
					<table class="widefat striped"><thead><tr><th>Müşteri</th><th>Neden</th><th>Bekleme</th></tr></thead><tbody>
					${(waiting.tickets || []).slice(0, 5).map((t) => `<tr><td><a href="admin.php?page=helpnest-inbox#${esc(t.id)}">${esc(t.customer || "Misafir")}</a></td><td>${esc(short(t.escalationReason || "—", 60))}</td><td>${t.waitingMinutes ? mins(t.waitingMinutes) : "—"}</td></tr>`).join("") || `<tr><td colspan="3">Temsilci bekleyen görüşme yok.</td></tr>`}
					</tbody></table><p><a href="admin.php?page=helpnest-inbox">Gelen kutusuna git →</a></p></div>
				<div class="card helpnest-card"><h2>Aktarım nedenleri</h2>
					<ul class="ul-disc">${(rep.handoffReasons || []).slice(0, 6).map((r) => `<li>${esc(r.reason)} <span class="description">(${r.count})</span></li>`).join("") || "<li>Aktarım yok.</li>"}</ul></div>
			</div>`;
		el.querySelectorAll("[data-range]").forEach((b) => b.onclick = () => { sessionStorage.setItem("hn_range", b.dataset.range); el.innerHTML = '<p class="description">Yükleniyor…</p>'; overview(el).catch((e) => fail(el, e)); });
	}

	// Form işleyicileri beklemeden bağlanır: aksi hâlde veri gelmeden basılan düğme formu tarayıcıyla gönderir.
	function bindSetupForms() {
		const pf = $("#helpnest-pdf-form");
		if (pf) pf.onsubmit = async (ev) => {
			ev.preventDefault();
			const msg = $(".helpnest-msg", pf), body = new FormData(pf);
			msg.textContent = "Yükleniyor…";
			try { const r = await api("policy-pdf", { method: "POST", body }); msg.textContent = r.detail || "Yüklendi."; setupStatus(); policyContent(); }
			catch (e) { msg.textContent = errText(e); }
		};
	}

	async function setupAppearance() {
		const form = $("#helpnest-widget-form");
		if (!form) return;
		const fields = form.elements;
		const fieldset = $("fieldset", form), msg = $(".helpnest-msg", form);
		const preview = $("#hn-widget-preview"), frame = $("iframe", preview), launcher = $(".helpnest-launcher-preview", preview);
		const url = new URL(frame.dataset.src);
		url.searchParams.set("preview", "1");
		url.searchParams.set("po", location.origin);
		const choices = [
			[fields.customHeader, fields.chatHeaderColor, "header"],
			[fields.customAccent, fields.chatAccentColor, "accent"],
		];
		const values = () => ({
			position: fields.position.value, color: fields.color.value, greeting: fields.greeting.value,
			theme: fields.theme.value,
			chatHeaderColor: fields.customHeader.checked ? fields.chatHeaderColor.value : "",
			chatAccentColor: fields.customAccent.checked ? fields.chatAccentColor.value : "",
		});
		function refreshPreview() {
			const theme = fields.theme.selectedOptions[0];
			for (const [custom, picker, preset] of choices) {
				picker.disabled = !custom.checked;
				if (!custom.checked) picker.value = theme.dataset[preset];
			}
			const appearance = values();
			launcher.classList.toggle("is-left", appearance.position === "left");
			$("span", launcher).style.backgroundColor = appearance.color;
			frame.contentWindow?.postMessage({ type: "helpnest-theme-preview", appearance, greeting: appearance.greeting }, url.origin);
		}
		form.addEventListener("input", refreshPreview);
		frame.addEventListener("load", refreshPreview);
		frame.src = url.href;
		form.onsubmit = async (ev) => {
			ev.preventDefault();
			if (fieldset.disabled) return;
			const data = values();
			fieldset.disabled = true;
			msg.textContent = "Kaydediliyor…";
			try {
				await panel("api/widget-settings", { method: "PUT", data });
				msg.textContent = "Görünüm kaydedildi.";
			} catch (e) { msg.textContent = errText(e); }
			finally { fieldset.disabled = false; }
		};
		try {
			const settings = await panel("api/widget-settings");
			fields.position.value = settings.position;
			fields.color.value = settings.color;
			fields.greeting.value = settings.greeting || "";
			fields.theme.value = ["classic", "airy", "night"].includes(settings.theme) ? settings.theme : "classic";
			for (const [custom, picker] of choices) {
				const color = settings[picker.name];
				custom.checked = /^#[0-9a-f]{6}$/i.test(color || "");
				if (custom.checked) picker.value = color;
			}
			refreshPreview();
			fieldset.disabled = false;
		} catch (e) { msg.textContent = errText(e); }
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
		await Promise.all([setupStatus(), setupAppearance()]);
	}

	// ---------- Kurulum: politika içeriği (belge metni, modelin çıkardığı kurallar, uygulanan değerler) ----------
	const ruleNames = {
		returnDays: ["İade süresi", (v) => v + " gün"], freeShippingKurus: ["Ücretsiz kargo alt sınırı", tl], shippingKurus: ["Kargo ücreti", tl],
		returnsEnabled: ["İade kabul ediliyor", (v) => (v ? "evet" : "hayır")], visualRequired: ["İadede fotoğraf gerekli", (v) => (v ? "evet" : "hayır")],
		cancellationConditions: ["İptal koşulları", String], addressChangeConditions: ["Adres değişikliği", String], refundMethod: ["Para iadesi yöntemi", String],
		campaignRules: ["Kampanya kuralları", String], accountDeletionConditions: ["Hesap silme", String],
	};
	const proposalStatus = { PENDING: "Onay bekliyor", APPROVED: "Onaylandı ve uygulanıyor", REJECTED: "Reddedildi", SUPERSEDED: "Yeni belgeyle geçersiz" };
	async function policyContent() {
		const el = $("#helpnest-policy-content"); if (!el) return;
		let d;
		try { d = await panel("api/policies/content"); } catch (e) { fail(el, e); return; }
		if (!d.documents.length) { el.innerHTML = `<p>Henüz politika belgesi yüklenmedi.</p>`; return; }
		const ap = d.applied || {};
		const latest = (d.proposals || [])[0];
		const rules = latest ? Object.entries(ruleNames).filter(([k]) => latest.rules[k] !== null && latest.rules[k] !== undefined && latest.rules[k] !== "") : [];
		const ev = (latest && latest.rules.evidence) || {};
		const docName = Object.fromEntries(d.documents.map((x) => [x.id, x.fileName]));
		const st = { p: 1, q: "" };
		el.innerHTML = `
			<h3>Yüklenen belgeler</h3>
			<table class="widefat striped"><thead><tr><th>Dosya</th><th>Sayfa</th><th>Karakter</th><th>Bilgi parçası</th><th>Yüklendi</th></tr></thead><tbody>
			${d.documents.map((x) => `<tr><td>${esc(x.fileName)}</td><td>${x.pages}</td><td>${Number(x.characters).toLocaleString("tr-TR")}</td><td>${x.chunks}</td><td>${esc(dt(x.uploadedAt))}</td></tr>`).join("")}
			</tbody></table>
			<h3>Asistanın uyguladığı kurallar</h3>
			<table class="widefat"><tbody>
				<tr><th>İade süresi</th><td>${ap.returnDays} gün</td></tr>
				<tr><th>Ücretsiz kargo alt sınırı</th><td>${tl(ap.freeShippingKurus)}</td></tr>
				<tr><th>Kargo ücreti</th><td>${tl(ap.shippingKurus)}</td></tr>
				<tr><th>İade kabulü</th><td>${ap.returnsEnabled ? "açık" : "kapalı"}</td></tr>
			</tbody></table>
			<p class="description">Asistan sipariş tutarı, kargo ve iade süresi hesaplarını bu değerlerle yapar. Değerler belgeden çıkarılan kurallar onaylanınca güncellenir.</p>
			<h3>Belgeden öğrenilen kurallar${latest ? ` <span class="description">(${esc(latest.fileName)}, sürüm ${latest.version} · ${esc(proposalStatus[latest.status] || latest.status)})</span>` : ""}</h3>
			${rules.length ? `<table class="widefat striped"><thead><tr><th>Kural</th><th>Değer</th><th>Belgedeki cümle</th></tr></thead><tbody>
				${rules.map(([k, [label, fmt]]) => `<tr><td>${esc(label)}</td><td><strong>${esc(fmt(latest.rules[k]))}</strong></td><td class="description">${ev[k] ? `“${esc(ev[k].quote)}” <span>(s. ${ev[k].page})</span>` : "—"}</td></tr>`).join("")}</tbody></table>
				${latest.uncertainty ? `<p class="description"><strong>Emin olunamayanlar:</strong> ${esc(latest.uncertainty)}</p>` : ""}
				${latest.status === "PENDING" ? `<p class="description">Bu kurallar onay bekliyor; onaylanana kadar asistan yukarıdaki uygulanan değerleri kullanır. Onaylarsanız iade süresi, kargo ücreti ve ücretsiz kargo sınırı bu değerlerle güncellenir.</p>
					<p><button type="button" class="button button-primary" data-prop="approve" data-id="${latest.id}">Kuralları onayla ve uygula</button> <button type="button" class="button" data-prop="reject" data-id="${latest.id}">Reddet</button> <span class="helpnest-msg" id="hn-prop-msg"></span></p>` : ""}`
				: `<p class="description">Belgeden yapılandırılmış kural çıkarılmadı. Asistan yine de belge metnindeki cümlelerle cevap verir.</p>`}
			<h3>Belge metni (asistanın okuduğu bilgi parçaları)</h3>
			<p class="description">Asistan müşteri sorusuna en uygun parçayı bulur ve cevabı bu metinden verir. ${d.site ? `Ayrıca siteden öğrenilen ${d.site} sayfa var (aşağıda "Siteyi öğren").` : ""}</p>
			<p><input type="search" id="hn-chunk-q" class="regular-text" placeholder="Metinde ara (ör. kargo, iade)"></p>
			<div id="hn-chunks"></div>`;
		const box = $("#hn-chunks", el);
		const draw = () => {
			const ql = st.q.toLocaleLowerCase("tr-TR");
			const rows = ql ? d.chunks.filter((c) => (c.text + " " + c.section).toLocaleLowerCase("tr-TR").includes(ql)) : d.chunks;
			box.innerHTML = page(rows, st.p).map((c) => `<details class="helpnest-chunk"><summary><strong>${esc(c.section || "Bölüm")}</strong> <span class="description">· ${esc(docName[c.documentId] || "")} s. ${c.page}</span><br><span class="description">${esc(short(c.text, 160))}</span></summary><div class="helpnest-chunk-text">${esc(c.text).replace(/\n/g, "<br>")}</div></details>`).join("")
				|| "<p>Eşleşen parça yok.</p>";
			box.insertAdjacentHTML("beforeend", pager(rows.length, st.p));
		};
		box.onclick = (ev2) => { const b = ev2.target.closest("[data-page]"); if (b) { st.p = +b.dataset.page; draw(); } };
		el.querySelectorAll("[data-prop]").forEach((b) => b.onclick = async () => {
			const msg = $("#hn-prop-msg"), path = `api/policies/proposals/${b.dataset.id}/${b.dataset.prop}`;
			b.disabled = true;
			try {
				try { await panel(path, { method: "POST", data: {} }); }
				catch (e) {
					if (b.dataset.prop !== "approve" || !/[Çç]elişen/.test(errText(e)) || !window.confirm("Belgede birbiriyle çelişen kurallar var (ayrıntı: \"Emin olunamayanlar\"). Yine de bu değerler uygulansın mı?")) throw e;
					await panel(path, { method: "POST", data: { acceptConflicts: true } });
				}
				await policyContent(); setupStatus();
			} catch (e) { msg.textContent = errText(e); b.disabled = false; }
		});
		$("#hn-chunk-q", el).oninput = (ev2) => { st.q = ev2.target.value.trim(); st.p = 1; draw(); };
		draw();
	}

	const senderClass = (s) => (s === "Müşteri" ? "is-customer" : s === "Müşteri Temsilcisi" ? "is-agent" : s === "Sistem" ? "is-system" : "is-ai");
	async function inbox(el) {
		const list = $(".helpnest-list", el), detail = $(".helpnest-detail", el);
		const st = { tab: "", q: "", p: 1, data: [] };
		const defs = [["", "Tümü"], ["waiting", "Temsilci bekliyor"], ["agent", "Temsilcide"], ["ai", "Asistanda"], ["resolved", "Çözüldü"]];
		async function fetchList() { const d = await panel("api/inbox" + (st.q ? "?q=" + encodeURIComponent(st.q) : "")); st.data = d.tickets || []; }
		function draw() {
			const counts = {};
			st.data.forEach((t) => { counts[t.status] = (counts[t.status] || 0) + 1; });
			const rows = st.tab ? st.data.filter((t) => t.status === st.tab) : st.data;
			st.p = Math.min(st.p, Math.max(1, Math.ceil(rows.length / PAGE)));
			const cur = location.hash.slice(1);
			list.innerHTML = `<form class="helpnest-toolbar" id="hn-inbox-search"><input type="search" name="q" class="regular-text" value="${esc(st.q)}" placeholder="Müşteri adı, mesaj ya da sipariş no"> <button class="button">Ara</button>${st.q ? ` <button type="button" class="button-link" data-clear="1">Aramayı temizle</button>` : ""}</form>
				${tabs(defs, st.tab, counts, st.data.length)}
				<table class="widefat striped helpnest-table"><thead><tr><th>Müşteri</th><th>Durum</th><th>Son mesaj</th><th>Son hareket</th><th>Bekleme</th></tr></thead><tbody>
				${page(rows, st.p).map((t) => `<tr class="${t.id === cur ? "is-active" : ""}"><td><a href="#${esc(t.id)}" data-t="${esc(t.id)}"><strong>${esc(t.customer || "Misafir")}</strong></a>${t.escalationReason ? `<br><span class="description">${esc(short(t.escalationReason, 50))}</span>` : ""}</td>
					<td>${badge(t.status, statusTr[t.status] || t.status)}</td><td>${esc(short(t.lastMessage, 70))}</td>
					<td>${esc(dt(t.updatedAt))}<br><span class="description">${esc(ago(t.updatedAt))}</span></td><td>${t.waitingMinutes ? esc(mins(t.waitingMinutes)) : "—"}</td></tr>`).join("")
					|| `<tr><td colspan="5">${st.q ? "Aramayla eşleşen görüşme yok." : "Görüşme yok."}</td></tr>`}
				</tbody></table>${pager(rows.length, st.p)}
				<p class="description">Liste en son 300 görüşmeyi gösterir.</p>`;
		}
		async function loadTicket(id) {
			const t = await panel("api/inbox/" + encodeURIComponent(id));
			const openT = ["AI", "TEMSILCI"].includes(t.state);
			const stateTr = { AI: "Asistanda", TEMSILCI: "Temsilcide", COZULDU: "Çözüldü", KAPATILDI: "Kapatıldı" };
			const last = t.messages.length ? t.messages[t.messages.length - 1].createdAt : t.createdAt;
			detail.innerHTML = `<div class="card helpnest-card"><h2>${esc(t.customer || "Misafir")} ${badge((t.state || "").toLowerCase(), stateTr[t.state] || t.state)}</h2>
				<p class="helpnest-meta"><span>Başladı: <strong>${esc(dt(t.createdAt))}</strong></span><span>Son mesaj: <strong>${esc(dt(last))}</strong> (${esc(ago(last))})</span><span>${t.messages.length} mesaj</span>${t.rating != null ? `<span>Puan: ${esc(t.rating)}/5</span>` : ""}</p>
				${t.escalationReason ? `<p><strong>Aktarım nedeni:</strong> ${esc(t.escalationReason)}</p>` : ""}
				${t.contextSummary ? `<details><summary>Asistanın özeti</summary><p>${esc(t.contextSummary)}</p></details>` : ""}
				<div class="helpnest-msgs">${t.messages.map((m) => `<div class="helpnest-msg-row ${senderClass(m.sender)}"><div class="helpnest-msg-head"><strong>${esc(m.sender)}</strong><time>${esc(dt(m.createdAt))}</time></div><div>${esc(m.message).replace(/\n/g, "<br>")}</div></div>`).join("")}</div>
				${openT ? `<form id="hn-reply"><textarea class="large-text" rows="3" required placeholder="Müşteriye yanıt"></textarea><p><button class="button button-primary">Yanıt gönder</button> <button type="button" class="button" id="hn-close">Görüşmeyi kapat</button> <span class="helpnest-msg"></span></p></form>` : "<p class=\"description\">Görüşme kapalı.</p>"}</div>`;
			const f = $("#hn-reply");
			if (f) f.onsubmit = async (ev) => {
				ev.preventDefault();
				try { await panel(`api/tickets/${encodeURIComponent(id)}/reply`, { method: "POST", data: { message: $("textarea", f).value } }); await loadTicket(id); await refresh(); }
				catch (e) { $(".helpnest-msg", f).textContent = errText(e); }
			};
			const c = $("#hn-close");
			if (c) c.onclick = async () => { try { await panel(`api/tickets/${encodeURIComponent(id)}/close`, { method: "POST" }); await loadTicket(id); await refresh(); } catch (e) { $(".helpnest-msg", f).textContent = errText(e); } };
		}
		async function refresh() { await fetchList(); draw(); }
		list.onclick = (ev) => {
			const pg = ev.target.closest("[data-page]"), tb = ev.target.closest("[data-tab]"), a = ev.target.closest("[data-t]"), cl = ev.target.closest("[data-clear]");
			if (pg) { st.p = +pg.dataset.page; draw(); }
			else if (tb) { st.tab = tb.dataset.tab; st.p = 1; draw(); }
			else if (cl) { st.q = ""; st.p = 1; refresh().catch((e) => fail(list, e)); }
			else if (a) { ev.preventDefault(); location.hash = a.dataset.t; draw(); loadTicket(a.dataset.t).catch((e) => fail(detail, e)); }
		};
		list.onsubmit = (ev) => { ev.preventDefault(); st.q = ev.target.q.value.trim(); st.p = 1; refresh().catch((e) => fail(list, e)); };
		await refresh();
		if (location.hash.length > 1) loadTicket(location.hash.slice(1)).catch((e) => fail(detail, e));
	}

	async function train(el) {
		el.innerHTML = `<div class="card helpnest-card" id="hn-faqs"><p class="description">Yükleniyor…</p></div><div class="card helpnest-card" id="hn-clusters"><p class="description">Yükleniyor…</p></div>`;
		const fBox = $("#hn-faqs", el), cBox = $("#hn-clusters", el);
		const st = { p: 1, faqs: [], adding: false, editing: 0 };
		const faqForm = (f) => `<form class="helpnest-faq-form" data-id="${f ? f.id : 0}">
			<p><label>Soru<br><input type="text" name="question" class="large-text" required minlength="4" maxlength="300" value="${esc(f ? f.question : "")}" placeholder="Örn. Hafta sonu teslimat yapıyor musunuz?"></label></p>
			<p><label>Asistanın vereceği cevap<br><textarea name="answer" class="large-text" rows="3" required minlength="4" maxlength="2000" placeholder="Örn. Cumartesi 10:00–16:00 arası teslimat yapıyoruz; pazar günü teslimat yok.">${esc(f ? f.answer : "")}</textarea></label></p>
			<p><button class="button button-primary">${f ? "Değişikliği kaydet" : "Ekle"}</button> <button type="button" class="button" data-cancel="1">Vazgeç</button> <span class="helpnest-msg"></span></p></form>`;
		function drawFaqs() {
			const rows = st.faqs;
			st.p = Math.min(st.p, Math.max(1, Math.ceil(rows.length / PAGE)));
			fBox.innerHTML = `<div class="helpnest-head"><h2>Soru ve cevaplarınız</h2><button type="button" class="button button-primary" data-add="1" ${st.adding ? "disabled" : ""}>+ Soru ekle</button></div>
				<p class="description">Müşteri buradaki bir soruya benzer bir şey sorduğunda asistan sizin yazdığınız cevabı verir (anlamca benzerlik aranır, birebir aynı cümle gerekmez). Kaydettiğinizde asistan hemen yeniden eğitilir.</p>
				${st.adding ? faqForm(null) : ""}
				<table class="widefat striped helpnest-table"><thead><tr><th style="width:32%">Soru</th><th>Cevap</th><th style="width:13%">Kaynak</th><th style="width:14%"></th></tr></thead><tbody>
				${page(rows, st.p).map((f) => st.editing === f.id ? `<tr><td colspan="4">${faqForm(f)}</td></tr>`
					: `<tr><td><strong>${esc(f.question)}</strong></td><td>${esc(f.answer).replace(/\n/g, "<br>")}</td><td class="description">${f.custom ? "Sizin eklediğiniz" : "Kurulumda eklenen"}</td>
						<td><button type="button" class="button button-small" data-edit="${f.id}">Düzenle</button> <button type="button" class="button button-small button-link-delete" data-del="${f.id}">Sil</button></td></tr>`).join("")
					|| `<tr><td colspan="4">Henüz soru-cevap yok. "+ Soru ekle" ile ilk sorunuzu yazın.</td></tr>`}
				</tbody></table>${pager(rows.length, st.p)}`;
		}
		async function loadFaqs() { st.faqs = (await panel("api/faqs")).faqs || []; drawFaqs(); }
		async function save(form, question, answer) {
			const msg = $(".helpnest-msg", form), id = +form.dataset.id;
			msg.textContent = "Kaydediliyor…";
			await panel("api/faqs", { method: "POST", data: id ? { id, question, answer } : { question, answer } });
			st.adding = false; st.editing = 0; await loadFaqs();
		}
		fBox.onclick = async (ev) => {
			const t = ev.target;
			if (t.closest("[data-add]")) { st.adding = true; st.editing = 0; drawFaqs(); $("input[name=question]", fBox).focus(); }
			else if (t.closest("[data-cancel]")) { st.adding = false; st.editing = 0; drawFaqs(); }
			else if (t.closest("[data-edit]")) { st.editing = +t.closest("[data-edit]").dataset.edit; st.adding = false; drawFaqs(); }
			else if (t.closest("[data-page]")) { st.p = +t.closest("[data-page]").dataset.page; drawFaqs(); }
			else if (t.closest("[data-del]")) {
				const id = +t.closest("[data-del]").dataset.del, f = st.faqs.find((x) => x.id === id);
				if (!window.confirm(`"${f ? f.question : ""}" silinsin mi? Asistan bu cevabı artık vermez.`)) return;
				try { await panel("api/faqs/" + id, { method: "DELETE" }); await loadFaqs(); } catch (e) { alert(errText(e)); }
			}
		};
		fBox.onsubmit = async (ev) => {
			ev.preventDefault(); const f = ev.target;
			try { await save(f, f.question.value.trim(), f.answer.value.trim()); } catch (e) { $(".helpnest-msg", f).textContent = errText(e); }
		};

		async function loadClusters() {
			const c = await panel("api/reports/clusters");
			const head = `<h2>Asistanın cevaplayamadığı sorular</h2>
				<p class="description">Müşterilerin sorduğu ama asistanın cevap veremediği (“bulamadım” dediği ya da temsilciye aktardığı) mesajlar anlamca benzerliklerine göre gruplanır. Grup başlığı, gruptaki en tipik müşteri mesajıdır; müşterinin kendi yazımı olduğu için yazım hatası ya da eksik cümle içerebilir. Soruyu düzeltip cevabı yazın; ikisi birlikte yukarıdaki listeye eklenir.</p>`;
			if (!c.available || !c.clusters.length) { cBox.innerHTML = head + `<p>${esc(c.reason || "Henüz gruplanacak soru yok.")}</p>`; return; }
			cBox.innerHTML = head + c.clusters.map((k, i) => `<div class="helpnest-cluster">
				<p><strong>${k.size} müşteri mesajı</strong> <span class="description">· son 7 gün ${k.last7Days}, önceki 7 gün ${k.previous7Days}</span></p>
				<details><summary class="description">Müşterilerin yazdığı örnekler</summary><ul class="ul-disc">${k.examples.map((e) => `<li>“${esc(e)}”</li>`).join("")}</ul></details>
				<form data-i="${i}"><p><label>Soru<br><input type="text" class="large-text" name="question" required minlength="4" maxlength="300" value="${esc(k.title)}"></label></p>
				<p><label>Cevap<br><textarea class="large-text" name="answer" rows="2" required minlength="4" maxlength="2000" placeholder="Mağazanın cevabı"></textarea></label></p>
				<p><button class="button button-primary">Soru-cevap olarak ekle</button> <span class="helpnest-msg"></span></p></form></div>`).join("");
			cBox.onsubmit = async (ev) => {
				ev.preventDefault(); const f = ev.target, msg = $(".helpnest-msg", f);
				try { await panel("api/faqs", { method: "POST", data: { question: f.question.value.trim(), answer: f.answer.value.trim() } }); msg.textContent = "Eklendi."; f.answer.value = ""; await loadFaqs(); }
				catch (e) { msg.textContent = errText(e); }
			};
		}
		await Promise.all([loadFaqs().catch((e) => fail(fBox, e)), loadClusters().catch((e) => fail(cBox, e))]);
	}

	function llmCard(l) {
		return `<div class="helpnest-head"><h2>NestLM (büyük dil modeli)</h2>
			<label class="helpnest-switch"><input type="checkbox" id="hn-llm" ${l.enabled ? "checked" : ""} ${l.serverOff ? "disabled" : ""}><span class="helpnest-switch-ui" aria-hidden="true"></span><span>${l.enabled ? "Açık" : "Kapalı"}</span></label></div>
			${l.serverOff ? `<div class="notice notice-info inline"><p>NestLM bu HelpNest sunucusunda kapalı başlatıldı (HELPNEST_LLM_MODE=off). Buradan açılamaz; sunucuyu dil modeliyle başlatın.</p></div>` : ""}
			<p><strong>Açıkken:</strong> asistanın cevapları NestLM ile daha doğal bir dille yeniden yazılır; kurallarda ve belgelerde birebir karşılığı olmayan sorularda NestLM belgeye dayanan bir cevap dener. Yeniden yazılan cümlede tutar, tarih ya da kural belgeden farklıysa cevap kullanılmaz, asıl cevap gider.</p>
			<p><strong>Kapalıyken:</strong> asistan yalnızca küçük modellerle (aşağıdaki tablo) ve belgedeki cümlelerle cevap verir. Daha hızlıdır ve sunucuda ekran kartı gerekmez.</p>
			<p class="description">Her iki durumda da sipariş, iptal ve iade işlemlerini NestLM seçmez; işlem kararı niyet modelinden ve sizin kurallarınızdan gelir.
			NestLM sunucusu: ${l.reachable ? `<strong>çalışıyor</strong>${l.backend ? " (" + esc(l.backend) + ")" : ""}` : "<strong>ulaşılamıyor</strong>, açık olsa bile kullanılamaz; asistan NestLM olmadan cevap verir"}.
			${l.storeSetting ? "Bu ayar mağazanız için kaydedildi." : `Henüz seçim yapılmadı; sunucu varsayılanı (${esc(l.serverDefault)}) geçerli.`}</p>
			<p class="helpnest-msg" id="hn-llm-msg"></p>`;
	}
	async function models(el) {
		const [o, a] = await Promise.all([panel("api/models/overview"), panel("api/woo-returns/agreement").catch(() => null)]);
		const stateBadge = (s) => badge(s === "kullanımda" ? "ok" : s.startsWith("kullanılmıyor") ? "off" : "warn", s);
		el.innerHTML = `<div class="card helpnest-card" id="hn-llm-card">${llmCard(o.llm)}</div>
			<div class="card helpnest-card"><h2>Asistanın kullandığı küçük modeller</h2>
			<p class="description">Bu modeller HelpNest sunucusunda çalışır, internete veri göndermez ve her açılışta dosya özetiyle (SHA-256) doğrulanır. "Sentetik veri" yazan ölçümler örnek veriyle alınmıştır; gerçek mağazada sonuç farklı olabilir.</p>
			<table class="widefat striped helpnest-table"><thead><tr><th>Model</th><th>Ne yapar</th><th>Nerede kullanılır</th><th>Durum</th><th>Ölçüm</th></tr></thead><tbody>
			${o.models.map((m) => `<tr><td><strong>${esc(m.title)}</strong><br><code>${esc(m.name)}</code>${m.version ? ` <span class="description">${esc(m.version)}</span>` : ""}</td><td>${esc(m.what)}</td><td>${esc(m.where)}</td><td>${stateBadge(m.state)}</td><td class="description">${esc(m.metric)}</td></tr>`).join("")}
			</tbody></table>
			${a ? `<p><strong>Görsel iade modeli, gerçek kararlarınızla:</strong> son ${a.days} günde model önerisi ile kararınız ${a.decided ? `%${Math.round(a.rate * 100)} uyuştu (${a.agree}/${a.decided} talep)` : "henüz karşılaştırılacak karar yok"}. Öneri verilmeyen talep: ${a.withoutSuggestion}.</p>` : ""}</div>`;
		const card = $("#hn-llm-card", el);
		card.onchange = async (ev) => {
			if (ev.target.id !== "hn-llm") return;
			const box = ev.target; box.disabled = true;
			try { const l = await panel("api/llm-settings", { method: "PUT", data: { enabled: box.checked } }); card.innerHTML = llmCard(l); $("#hn-llm-msg", card).textContent = l.enabled ? "NestLM açıldı." : "NestLM kapatıldı."; }
			catch (e) { box.checked = !box.checked; box.disabled = false; $("#hn-llm-msg", card).textContent = errText(e); }
		};
	}


	// ---------- Prompt 03: İade talepleri ----------
	const retStatus = { inceleniyor: "İnceleniyor", onaylandi: "Onaylandı", reddedildi: "Reddedildi", iade_edildi: "İade edildi" };
	const reasonTr = { curuk: "Çürük", ezik: "Ezik", eksik: "Eksik", yanlis_urun: "Yanlış ürün", diger: "Diğer" };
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
	const retClass = { inceleniyor: "waiting", onaylandi: "ok", reddedildi: "high", iade_edildi: "resolved" };
	async function returns(el) {
		const list = $(".helpnest-list", el), detail = $(".helpnest-detail", el);
		const st = { tab: "", p: 1, data: null };
		const defs = [["", "Tümü"], ["inceleniyor", "İnceleniyor"], ["onaylandi", "Onaylandı"], ["reddedildi", "Reddedildi"], ["iade_edildi", "İade edildi"]];
		async function loadList() { st.data = await panel("api/woo-returns"); draw(); }
		function draw() {
			const d = st.data, a = d.agreement, all = d.returns || [], counts = {};
			all.forEach((r) => { counts[r.status] = (counts[r.status] || 0) + 1; });
			const rows = st.tab ? all.filter((r) => r.status === st.tab) : all;
			st.p = Math.min(st.p, Math.max(1, Math.ceil(rows.length / PAGE)));
			const cur = location.hash.slice(1);
			list.innerHTML = `<p class="description">Son ${a.days} gün: model önerisi ile kararınız ${a.decided ? `%${Math.round(a.rate * 100)} uyuştu (${a.agree}/${a.decided})` : "henüz karşılaştırılacak karar yok"}.</p>
				${tabs(defs, st.tab, counts, all.length)}
				<table class="widefat striped helpnest-table"><thead><tr><th>Talep tarihi</th><th>Sipariş / ürün</th><th>Neden</th><th>Tutar</th><th>Model önerisi</th><th>Durum</th></tr></thead><tbody>${page(rows, st.p).map((r) => {
					let s = {}; try { s = JSON.parse(r.suggestion || "{}"); } catch (e) { s = {}; }
					const flag = r.alertCount > 0 ? `<br>${badge("warn", "İncelemenizi öneririz")}` : "";
					return `<tr class="${String(r.id) === cur ? "is-active" : ""}" data-r="${r.id}" style="cursor:pointer"><td>${esc(dt(r.createdAt))}<br><span class="description">${esc(ago(r.createdAt))}</span></td>
						<td><a href="#${r.id}" data-r="${r.id}"><strong>#${esc(r.orderNumber)}</strong></a> · ${esc(r.productName)} × ${r.quantity}${flag}</td>
						<td>${esc(reasonTr[r.reason] || r.reason)}</td><td>${tl(r.lineTotalKurus)}</td><td class="description">${esc(suggestionText(s))}</td>
						<td>${badge(retClass[r.status] || "off", retStatus[r.status] || r.status)}${r.autoApproved ? `<br>${badge("ai", "Yapay zekâ onayladı")}` : ""}${r.decidedAt ? `<br><span class="description">${esc(dt(r.decidedAt))}</span>` : ""}<br><button type="button" class="button button-small" data-r="${r.id}" style="margin-top:4px">${r.status === "inceleniyor" ? "İncele / Onayla" : "Detay"}</button></td></tr>`;
				}).join("") || `<tr><td colspan="6">${st.tab ? "Bu durumda talep yok." : "İade talebi yok."}</td></tr>`}</tbody></table>${pager(rows.length, st.p)}${precisionText(d.alertPrecision)}`;
		}
		async function loadDetail(id, flash) {
			const r = await panel("api/woo-returns/" + id);
			const s = r.suggestion || {};
			const photos = (r.photos || []).map((p) => `<a href="${cfg.restPhoto}${r.id}/${p.n}?t=${encodeURIComponent(p.token)}&_wpnonce=${cfg.restNonce}" target="_blank" rel="noopener"><img alt="İade fotoğrafı ${p.n}" class="helpnest-photo" src="${cfg.restPhoto}${r.id}/${p.n}?t=${encodeURIComponent(p.token)}&_wpnonce=${cfg.restNonce}"></a>`).join("");
			const open = r.status === "inceleniyor";
			const step = (label, at, done) => `<li class="${done ? "is-done" : ""}"><strong>${esc(label)}</strong><span>${at ? esc(dt(at)) : "—"}</span></li>`;
			const refundNote = "WooCommerce siparişine iade kaydı (tutar ve kalem) eklenir. Para otomatik gönderilmez ve stok değişmez; müşteriye ödemeyi siz yaparsınız. Sipariş tamamen iade edilirse WooCommerce siparişi “İade edildi” durumuna alır.";
			detail.innerHTML = `<div class="card helpnest-card">
				<h2>#${esc(r.orderNumber)} · ${esc(r.productName)} × ${r.quantity} ${badge(retClass[r.status] || "off", r.statusTr || retStatus[r.status] || r.status)}${r.autoApproved ? " " + badge("ai", "Yapay zekâ onayladı") : ""}</h2>
				${flash ? `<div class="notice notice-${flash[0]} inline helpnest-flash"><p>${esc(flash[1])}</p></div>` : ""}
				<ol class="helpnest-timeline">${step("Talep açıldı", r.createdAt, true)}${step(r.status === "reddedildi" ? "Reddedildi" : "Onaylandı", r.decidedAt, !!r.decidedAt)}${r.status === "reddedildi" ? "" : step("WooCommerce'te iade kaydı", r.refundedAt, !!r.refundedAt)}</ol>
				<table class="widefat helpnest-facts"><tbody>
					<tr><th>Neden</th><td>${esc(r.reasonTr || reasonTr[r.reason] || r.reason)}${r.description ? `<br><span class="description">“${esc(r.description)}”</span>` : ""}</td></tr>
					<tr><th>Tutar</th><td>${tl(r.lineTotalKurus)}</td></tr>
					<tr><th>Sipariş</th><td><a href="${cfg.orderEdit}${r.orderId}" target="_blank" rel="noopener">#${esc(r.orderNumber)} siparişini WooCommerce'te aç</a></td></tr>
				</tbody></table>
				${alertsBox(r)}
				<div>${photos || (r.photosDeleted ? "<p class=\"description\">Fotoğraflar saklama süresi dolduğu için silindi.</p>" : "")}</div>
				<h3>Model önerisi</h3><p>${esc(suggestionText(s))}${s.ModelVersion ? ` <span class="description">(model ${esc(s.ModelVersion)})</span>` : ""}</p>
				<ul class="ul-disc">${(s.Reasons || []).map((x) => `<li>${esc(x)}</li>`).join("")}</ul>
				${r.policy ? `<h3>Politika</h3><blockquote>${esc(r.policy.sentence)}</blockquote><p class="description">Kaynak: ${esc(r.policy.source || "politika belgesi")}</p>` : ""}
				${open ? `<form id="hn-decide"><h3>Karar</h3><p><label><input type="checkbox" name="notify" checked> Müşteriye WooCommerce e-postasıyla bildir</label></p>
					<p><label><input type="checkbox" name="wcrefund" checked> Onaylayınca WooCommerce'te iade kaydı oluştur (para hareketi yok)</label><br><span class="description">${esc(refundNote)}</span></p>
					<p><textarea name="reason" class="large-text" rows="2" placeholder="Gerekçe (ret için zorunlu, müşteriye gösterilir)"></textarea></p>
					<p><button class="button button-primary" data-a="approve">Onayla</button> <button class="button" data-a="reject">Reddet</button> <span class="helpnest-msg"></span></p>
					<p class="description">Ret kararı WooCommerce siparişine not olarak yazılır.</p></form>`
					: r.status === "onaylandi" ? `<p><button type="button" class="button button-primary" id="hn-wcrefund">WooCommerce'te iade kaydı oluştur</button> <span class="helpnest-msg" id="hn-wcrefund-msg"></span></p><p class="description">${esc(refundNote)} Tutarı kendiniz girmek isterseniz sipariş ekranındaki İade düğmesini kullanın; kayıt oluşunca talep kendiliğinden "İade edildi" olur.</p>`
					: r.decisionReason ? `<p><strong>Gerekçe:</strong> ${esc(r.decisionReason)}</p>` : ""}</div>`;
			async function wcRefund() {
				const rr = await api(`return-refund/${id}`, { method: "POST" });
				return rr.already ? "Bu talep için WooCommerce iade kaydı zaten vardı." : `WooCommerce'te iade kaydı oluşturuldu (${tl(rr.amountKurus)}). Para iadesini müşteriye siz yapın.`;
			}
			const wb = $("#hn-wcrefund");
			if (wb) wb.onclick = async () => {
				wb.disabled = true;
				try { const m = await wcRefund(); await loadDetail(id, ["success", m]); await loadList(); }
				catch (e) { $("#hn-wcrefund-msg").textContent = errText(e); wb.disabled = false; }
			};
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
				f.querySelectorAll("button").forEach((x) => { x.disabled = true; });
				let flash = null;
				try {
					await panel(`api/woo-returns/${id}/${b.dataset.a}`, { method: "POST", data: { reason: f.reason.value, notify: f.notify.checked } });
					if (b.dataset.a === "approve" && f.wcrefund.checked) {
						try { flash = ["success", "Talep onaylandı. " + await wcRefund()]; }
						catch (e) { flash = ["warning", "Talep onaylandı, ancak WooCommerce iade kaydı oluşturulamadı: " + errText(e)]; }
					} else flash = ["success", b.dataset.a === "approve" ? "Talep onaylandı." : "Talep reddedildi; WooCommerce siparişine not yazıldı."];
					await loadDetail(id, flash); await loadList();
				} catch (e) { msg.textContent = errText(e); f.querySelectorAll("button").forEach((x) => { x.disabled = false; }); }
			};
		}
		list.onclick = (ev) => {
			const pg = ev.target.closest("[data-page]"), tb = ev.target.closest("[data-tab]"), a = ev.target.closest("[data-r]");
			if (pg) { st.p = +pg.dataset.page; draw(); }
			else if (tb) { st.tab = tb.dataset.tab; st.p = 1; draw(); }
			else if (a) { ev.preventDefault(); location.hash = a.dataset.r; draw(); loadDetail(a.dataset.r).catch((e) => fail(detail, e)); }
		};
		await loadList();
		if (/^#\d+$/.test(location.hash)) loadDetail(location.hash.slice(1)).catch((e) => fail(detail, e));
		else {
			const first = (st.data?.returns || []).find((r) => r.status === "inceleniyor") || (st.data?.returns || [])[0];
			if (first) { location.hash = String(first.id); draw(); loadDetail(first.id).catch((e) => fail(detail, e)); }
		}
	}

	// Kurulum → Ürünler ve görsel model: WooCommerce ürünlerini görsel iade modelinin tanıdığı türlerle eşleştirme (sayfa başına 20 ürün).
	async function productClasses() {
		const el = $("#helpnest-classes"); if (!el) return;
		try {
			const d = await panel("api/woo-returns/product-classes");
			const choice = new Map(d.products.map((p) => [p.id, p.confirmed || p.suggested || ""]));
			const st = { p: 1, q: "", filter: "", dirty: false };
			const opts = (sel) => `<option value="">— kapsam dışı (yalnızca sizin incelemeniz) —</option>` + d.classes.map((c) => `<option value="${esc(c.key)}" ${c.key === sel ? "selected" : ""}>${esc(c.name)}</option>`).join("");
			const stateOf = (p) => (p.confirmed ? (choice.get(p.id) === p.confirmed ? "onaylı" : "değişti (kaydedin)") : choice.get(p.id) ? (p.suggested && choice.get(p.id) === p.suggested ? "öneri (kaydedince onaylanır)" : "seçildi (kaydedin)") : "eşleşme yok");
			const draw = () => {
				const ql = st.q.toLocaleLowerCase("tr-TR");
				const rows = d.products.filter((p) => (!ql || p.name.toLocaleLowerCase("tr-TR").includes(ql)) && (!st.filter || (st.filter === "on" ? !!choice.get(p.id) : !choice.get(p.id))));
				st.p = Math.min(st.p, Math.max(1, Math.ceil(rows.length / PAGE)));
				const matched = d.products.filter((p) => choice.get(p.id)).length;
				$("#hn-classes-body", el).innerHTML = `<table class="widefat striped helpnest-table"><thead><tr><th>WooCommerce ürünü</th><th>Görsel modeldeki karşılığı</th><th>Durum</th></tr></thead><tbody>
					${page(rows, st.p).map((p) => `<tr><td>${esc(p.name)} <span class="description">#${p.id}</span></td><td><select data-id="${p.id}">${opts(choice.get(p.id))}</select></td><td class="description">${esc(stateOf(p))}</td></tr>`).join("") || `<tr><td colspan="3">Eşleşen ürün yok.</td></tr>`}
					</tbody></table>${pager(rows.length, st.p)}<p class="description">${d.products.length} ürünün ${matched} tanesi modelle eşleşiyor.</p>`;
			};
			el.innerHTML = `<p>Bu liste WooCommerce mağazanızdaki ürünlerdir. Görsel iade modeli şu ${d.classes.length} meyve-sebzeyi tanır: <strong>${d.classes.map((c) => esc(c.name)).join(", ")}</strong>.</p>
				<p class="description">Her ürünü modelin tanıdığı türle eşleştirin. Müşteri bu ürün için iade fotoğrafı yüklediğinde model “fotoğraftaki ürün doğru mu, bozulmuş mu” önerisini verir; karar yine sizindir. Eşleştirilmeyen ürünlerde (ör. süt, ekmek) model çalışmaz, fotoğraflar yalnızca sizin incelemeniz için talebe eklenir. HelpNest'in ürün adına bakarak önerdiği eşleşmeler kaydedince onaylanır.</p>
				<form id="hn-classes"><div class="helpnest-toolbar"><input type="search" id="hn-classes-q" class="regular-text" placeholder="Ürün ara">
					<select id="hn-classes-f"><option value="">Tüm ürünler</option><option value="on">Eşleşenler</option><option value="off">Eşleşmeyenler</option></select></div>
				<div id="hn-classes-body"></div>
				<p><button class="button button-primary" type="submit">Eşleştirmeyi kaydet</button> <span class="helpnest-msg"></span></p></form>`;
			el.onchange = (ev) => {
				if (ev.target.matches("select[data-id]")) { choice.set(+ev.target.dataset.id, ev.target.value); st.dirty = true; $("#hn-classes .helpnest-msg").textContent = "Kaydedilmemiş değişiklik var."; }
				else if (ev.target.id === "hn-classes-f") { st.filter = ev.target.value; st.p = 1; draw(); }
			};
			$("#hn-classes-q", el).oninput = (ev) => { st.q = ev.target.value.trim(); st.p = 1; draw(); };
			el.onclick = (ev) => { const b = ev.target.closest("[data-page]"); if (b) { ev.preventDefault(); st.p = +b.dataset.page; draw(); } };
			$("#hn-classes").onsubmit = async (ev) => {
				ev.preventDefault();
				const items = d.products.map((p) => ({ product_id: p.id, product_name: p.name, class_key: choice.get(p.id) || "" }));
				const msg = $("#hn-classes .helpnest-msg");
				msg.textContent = "Kaydediliyor…";
				try { const r = await panel("api/woo-returns/product-classes", { method: "PUT", data: { items } }); await productClasses(); $("#hn-classes .helpnest-msg").textContent = `Kaydedildi (${r.saved} ürün).`; }
				catch (e) { msg.textContent = errText(e); }
			};
			draw();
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
		const q = d.questions, dm = d.demand;

		const questions = q.data ? `${q.state !== "tamam" ? empty(q.reason) : ""}
			${(q.data.signals || []).map((s) => `<div class="notice notice-warning inline"><p><strong>${esc(s.text)}</strong></p>
				<p class="description">Dayandığı sayılar: son 8 hafta ortalaması ${trNum(s.baseline)}, bu hafta ${s.current}; Poisson olasılığı ${s.p < 0.001 ? "< 0,001" : trNum(s.p, 3)}.</p>
				${s.needsTeaching ? `<p><a class="button" href="admin.php?page=helpnest-train">Bunu asistana öğretin</a> <span class="description">Bu konudaki soruların %${Math.round(s.unansweredRate * 100)}'i cevapsız kalıyor.</span></p>` : ""}</div>`).join("") || (q.state === "tamam" ? "<p>Bu hafta olağandışı bir artış yok.</p>" : "")}
			<table class="widefat striped"><thead><tr><th>Konu</th><th>Son 7 gün</th><th>8 hafta ort.</th><th>Örnek sorular</th><th>Cevaplanma</th><th></th></tr></thead><tbody>
			${(q.data.clusters || []).map((c) => `<tr><td><strong>${esc(c.name)}</strong></td><td>${c.last7}</td><td>${trNum(c.baseline)}</td><td>${(c.examples || []).map((e) => `“${esc(e)}”`).join("<br>")}</td><td class="description">${esc(c.answeredChange)}</td>
				<td>${sampleOn ? "" : `<button class="button button-small" data-rename="${c.id}" data-name="${esc(c.name)}">Adı değiştir</button>`}</td></tr>`).join("")}</tbody></table>
			${q.data.proposal ? `<div class="notice notice-info inline"><p>Hiçbir konuya uymayan ${q.data.proposal.size} yeni mesaj benzer: <strong>${esc(q.data.proposal.name)}</strong> adlı yeni bir konu ekleyelim mi? <button class="button button-small" id="hn-accept-cluster">Konuyu ekle</button></p></div>` : ""}
			<p class="description">${esc(q.data.method.note)} Küme merkezleri sabittir; konular haftadan haftaya kaymaz.</p>` : empty(q.reason);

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
	if (cfg.page === "helpnest-setup" && cfg.connected) { setup(); policyContent(); productClasses(); learn().catch((e) => fail($("#helpnest-learn"), e)); }
	const entry = map[cfg.page];
	if (entry && cfg.connected) { const el = $(entry[0]); if (el) entry[1](el).catch((e) => fail(el, e)); }
})();
