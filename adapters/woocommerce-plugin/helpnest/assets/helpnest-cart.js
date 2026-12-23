/* HelpNest: sohbetten WooCommerce sepetine ekleme (Prompt 06).
 * Yalnızca HelpNest kökeninden ve sayfadaki HelpNest çerçevesinden gelen {type: "helpnest-cart-add", token} mesajı kabul edilir.
 * Belirteç WordPress'te doğrulanır (imza, süre, tek kullanım); ürün aynı alan adındaki Store API ile eklenir. Fiyat tarayıcıdan alınmaz. */
(function () {
	var cfg = window.HelpNestCart || {};
	if (!cfg.origin) return;
	function frame() {
		var list = document.querySelectorAll("iframe");
		for (var i = 0; i < list.length; i++) { if ((list[i].src || "").indexOf(cfg.origin + "/embed.html") === 0) return list[i]; }
		return null;
	}
	function reply(win, token, ok, extra) {
		var msg = { type: "helpnest-cart-result", token: token, ok: ok };
		for (var k in extra) msg[k] = extra[k];
		win.postMessage(msg, cfg.origin);
	}
	window.addEventListener("message", function (e) {
		var f = frame();
		if (e.origin !== cfg.origin || !f || e.source !== f.contentWindow) return; // başka köken ya da başka pencere: yok sayılır
		var d = e.data || {};
		// Sohbet, mağaza sepetini (yalnızca ürün kimliği ve miktar) ve girişli müşterinin taze imzalı anahtarını ister.
		if (d.type === "helpnest-state-get" && typeof d.id === "string" && d.id.length <= 64) {
			var w = e.source, json = function (r) { return r.ok ? r.json() : null; }, none = function () { return null; };
			Promise.all([
				fetch(cfg.storeApi.replace(/\/add-item(\?.*)?$/, ""), { credentials: "same-origin", cache: "no-store" }).then(json).catch(none),
				d.token === true && cfg.tokenUrl ? fetch(cfg.tokenUrl, { credentials: "same-origin", cache: "no-store", headers: { "X-WP-Nonce": cfg.restNonce } }).then(json).catch(none) : null
			]).then(function (a) {
				w.postMessage({ type: "helpnest-state", id: d.id, token: a[1] && a[1].token || "",
					items: a[0] && a[0].items ? a[0].items.map(function (i) { return { id: i.id, quantity: i.quantity }; }) : null }, cfg.origin);
			});
			return;
		}
		// Sipariş veya otomatik iade sonrası üst bardaki demo bakiyeyi ve sepet rozetini sayfayı yenilemeden (widget kapanmadan) tazele.
		if (d.type === "helpnest-refresh-balance") {
			fetch(location.href, { credentials: "same-origin", cache: "no-store" })
				.then(function (r) { return r.ok ? r.text() : ""; })
				.then(function (html) {
					if (!html) return;
					var doc = new DOMParser().parseFromString(html, "text/html");
					[".hn-bakiye-rozet", ".hn-bakiye-ozet"].forEach(function (sel) {
						var fresh = doc.querySelector(sel), cur = document.querySelector(sel);
						if (fresh && cur) cur.innerHTML = fresh.innerHTML;
					});
					document.body.dispatchEvent(new CustomEvent("wc-blocks_added_to_cart", { bubbles: true }));
					if (window.wp && wp.data && wp.data.dispatch && wp.data.dispatch("wc/store/cart")) { try { wp.data.dispatch("wc/store/cart").invalidateResolutionForStore(); } catch (err) {} }
					if (window.jQuery) window.jQuery(document.body).trigger("wc_fragment_refresh");
				})
				.catch(function () {});
			return;
		}
		if (d.type !== "helpnest-cart-add" || typeof d.token !== "string" || !/^c1\.[A-Za-z0-9_-]+\.[0-9a-f]{64}$/.test(d.token)) return;
		var win = e.source;
		fetch(cfg.verify, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json", "X-WP-Nonce": cfg.restNonce }, body: JSON.stringify({ token: d.token }) })
			.then(function (r) { return r.json().then(function (j) { if (!r.ok) throw new Error(j.detail || "Doğrulanamadı"); return j; }); })
			.then(function (v) {
				function call(url, method, body) {
					return fetch(url, { method: method, credentials: "same-origin", headers: { "Content-Type": "application/json", "Nonce": cfg.storeNonce }, body: body ? JSON.stringify(body) : undefined })
						.then(function (r) { return r.json().then(function (cart) { if (!r.ok) throw new Error(cart.message || "Sepet güncellenemedi"); return cart; }); });
				}
				if (!v.set) return call(cfg.storeApi, "POST", { id: v.id, quantity: v.quantity }).then(function (cart) { return { v: v, cart: cart }; });
				// Sohbet sepeti eşitlemesi: ürünün mağaza sepetindeki miktarı belirteçteki hedefe getirilir (0 = çıkar); üst üste eklenmez.
				var base = cfg.storeApi.replace(/\/add-item(\?.*)?$/, "");
				return call(base, "GET").then(function (cart) {
					var item = (cart.items || []).filter(function (i) { return i.id === v.id; })[0];
					var done;
					if (item && v.quantity === 0) done = call(base + "/remove-item", "POST", { key: item.key });
					else if (item) done = item.quantity === v.quantity ? Promise.resolve(cart) : call(base + "/update-item", "POST", { key: item.key, quantity: v.quantity });
					else done = v.quantity > 0 ? call(cfg.storeApi, "POST", { id: v.id, quantity: v.quantity }) : Promise.resolve(cart);
					return done.then(function (c) { return { v: v, cart: c }; });
				});
			})
			.then(function (res) {
				document.body.dispatchEvent(new CustomEvent("wc-blocks_added_to_cart", { bubbles: true }));
				if (window.wp && wp.data && wp.data.dispatch && wp.data.dispatch("wc/store/cart")) { try { wp.data.dispatch("wc/store/cart").invalidateResolutionForStore(); } catch (e) {} }
				if (window.jQuery) window.jQuery(document.body).trigger("wc_fragment_refresh");
				reply(win, d.token, true, { product: res.v.id, items: res.cart.items_count });
			})
			.catch(function (err) { reply(win, d.token, false, { error: String(err && err.message || err) }); });
	});
})();
