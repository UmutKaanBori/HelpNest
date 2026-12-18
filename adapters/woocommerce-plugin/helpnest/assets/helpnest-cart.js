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
		if (d.type !== "helpnest-cart-add" || typeof d.token !== "string" || !/^c1\.[A-Za-z0-9_-]+\.[0-9a-f]{64}$/.test(d.token)) return;
		var win = e.source;
		fetch(cfg.verify, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json", "X-WP-Nonce": cfg.restNonce }, body: JSON.stringify({ token: d.token }) })
			.then(function (r) { return r.json().then(function (j) { if (!r.ok) throw new Error(j.detail || "Doğrulanamadı"); return j; }); })
			.then(function (v) {
				return fetch(cfg.storeApi, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json", "Nonce": cfg.storeNonce }, body: JSON.stringify({ id: v.id, quantity: v.quantity }) })
					.then(function (r) { return r.json().then(function (cart) { if (!r.ok) throw new Error(cart.message || "Sepete eklenemedi"); return { v: v, cart: cart }; }); });
			})
			.then(function (res) {
				document.body.dispatchEvent(new CustomEvent("wc-blocks_added_to_cart", { bubbles: true }));
				if (window.jQuery) window.jQuery(document.body).trigger("wc_fragment_refresh");
				reply(win, d.token, true, { product: res.v.id, items: res.cart.items_count });
			})
			.catch(function (err) { reply(win, d.token, false, { error: String(err && err.message || err) }); });
	});
})();
