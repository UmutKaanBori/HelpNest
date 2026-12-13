/* Shared UI helpers for the shop and the HelpNest console: theme, toasts, modal confirm, small renderers. */
(() => {
  const KEY = "helpnest_theme";
  // One calm light theme; the old dark preference is cleared.
  localStorage.removeItem(KEY);
  document.documentElement.dataset.theme = "light";

  const UI = {
    toggleTheme() {
      const next = document.documentElement.dataset.theme === "dark" ? "light" : "dark";
      document.documentElement.dataset.theme = next;
      localStorage.setItem(KEY, next);
    },

    esc(value) {
      return String(value ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
    },

    tl(value) {
      return `${Number(value || 0).toLocaleString("tr-TR", { minimumFractionDigits: 2, maximumFractionDigits: 2 })} TL`;
    },

    pct(value, digits = 0) {
      return `%${(Number(value || 0) * 100).toFixed(digits)}`;
    },

    toast(message, isError = false) {
      let host = document.querySelector(".toasts");
      if (!host) {
        host = document.createElement("div");
        host.className = "toasts";
        host.setAttribute("aria-live", "polite");
        document.body.appendChild(host);
      }
      const el = document.createElement("div");
      el.className = `toast${isError ? " error" : ""}`;
      el.textContent = message;
      host.appendChild(el);
      setTimeout(() => el.remove(), isError ? 5200 : 3600);
    },

    /** Promise-based confirm dialog that replaces window.confirm. bodyHtml must already be escaped. */
    /** validate(modalEl) may return an error message: the dialog then stays open and shows it. */
    confirm({ title, bodyHtml = "", confirmText = "Onayla", cancelText = "Vazgeç", danger = false, validate = null }) {
      return new Promise((resolve) => {
        const back = document.createElement("div");
        back.className = "modal-backdrop";
        back.innerHTML = `
          <div class="modal" role="dialog" aria-modal="true" aria-labelledby="ui-modal-title">
            <h3 id="ui-modal-title">${UI.esc(title)}</h3>
            <div class="text-2 small">${bodyHtml}</div>
            <div class="modal-error hidden" role="alert"></div>
            <div class="modal-actions">
              <button class="btn btn-ghost" data-r="0" type="button">${UI.esc(cancelText)}</button>
              <button class="btn ${danger ? "btn-danger" : "btn-primary"}" data-r="1" type="button">${UI.esc(confirmText)}</button>
            </div>
          </div>`;
        const finish = (r) => { back.remove(); document.removeEventListener("keydown", onKey); resolve(r); };
        const done = (r) => {
          if (r && validate) {
            const err = validate(back.querySelector(".modal"));
            if (err) {
              const box = back.querySelector(".modal-error");
              box.textContent = err;
              box.classList.remove("hidden");
              back.querySelector("[aria-invalid='true'], input, textarea, select")?.focus();
              return;
            }
          }
          finish(r);
        };
        const onKey = (e) => { if (e.key === "Escape") finish(false); if (e.key === "Enter" && e.target.tagName !== "TEXTAREA") done(true); };
        back.addEventListener("click", (e) => {
          if (e.target === back) return finish(false);
          const b = e.target.closest("[data-r]");
          if (b) done(b.dataset.r === "1");
        });
        document.addEventListener("keydown", onKey);
        document.body.appendChild(back);
        back.querySelector('[data-r="1"]').focus();
      });
    },

    /** Horizontal probability bars. rows: [{label, value (0..1), tone?}] */
    bars(rows, { max = 1, digits = 1 } = {}) {
      if (!rows.length) return `<div class="muted small">Veri yok.</div>`;
      return `<div class="bars">${rows.map((r, i) => `
        <div class="bar-row${i === 0 ? " top" : ""}">
          <span class="bar-label" title="${UI.esc(r.label)}">${UI.esc(r.label)}</span>
          <div class="meter ${r.tone || ""}"><span style="width:${Math.max(1.5, (r.value / max) * 100)}%"></span></div>
          <span class="bar-value">${UI.pct(r.value, digits)}</span>
        </div>`).join("")}</div>`;
    },

    /** Explainable decision checklist. checks: [{title, passed, detail}] */
    checklist(checks) {
      if (!checks?.length) return "";
      return `<ul class="checklist">${checks.map((c) => `
        <li class="${c.passed ? "pass" : "fail"}">
          <span class="ic">${c.passed ? "✓" : "!"}</span>
          <div><strong>${UI.esc(c.title)}</strong><span class="d">${UI.esc(c.detail)}</span></div>
        </li>`).join("")}</ul>`;
    },

    ring(value, label, tone = "var(--accent)") {
      const p = Math.round(Math.max(0, Math.min(1, value)) * 100);
      return `<div class="figure" style="color:${tone}">${UI.esc(label ?? `%${p}`)}</div>`;
    },

    parseJson(text) {
      try { return text ? JSON.parse(text) : null; } catch { return null; }
    },

    /** Wires a dropzone <label> containing an <input type=file> and an <img>. */
    dropzone(zone, onFile) {
      const input = zone.querySelector("input[type=file]");
      const img = zone.querySelector("img");
      const show = (file) => {
        if (!file) return;
        if (img) { img.src = URL.createObjectURL(file); img.classList.remove("hidden"); }
        onFile?.(file);
      };
      input.addEventListener("change", () => show(input.files?.[0]));
      ["dragenter", "dragover"].forEach((ev) => zone.addEventListener(ev, (e) => { e.preventDefault(); zone.classList.add("drag"); }));
      ["dragleave", "drop"].forEach((ev) => zone.addEventListener(ev, (e) => { e.preventDefault(); zone.classList.remove("drag"); }));
      zone.addEventListener("drop", (e) => {
        const file = e.dataTransfer?.files?.[0];
        if (!file) return;
        const dt = new DataTransfer(); dt.items.add(file); input.files = dt.files;
        show(file);
      });
    },
  };

  window.UI = UI;
  document.addEventListener("click", (e) => { if (e.target.closest("[data-theme-toggle]")) UI.toggleTheme(); });
})();
