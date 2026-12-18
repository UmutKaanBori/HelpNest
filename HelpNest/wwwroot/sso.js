// WordPress'ten gelen 60 saniyelik tek kullanımlık giriş belirtecini panel oturumuna çevirir.
// Belirteç URL parçasında gelir (sunucu günlüğüne düşmez) ve hemen adres çubuğundan silinir.
(async () => {
  const token = new URLSearchParams(location.hash.slice(1)).get("t") || "";
  history.replaceState(null, "", location.pathname);
  const msg = document.getElementById("msg");
  if (!token) { msg.textContent = "Giriş bağlantısı eksik."; return; }
  try {
    const r = await fetch("/api/auth/sso", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ token }) });
    const d = await r.json();
    if (!r.ok) throw new Error(d.detail || `HTTP ${r.status}`);
    localStorage.setItem("helpnest_token", d.token);
    location.replace("/");
  } catch (e) { msg.textContent = e.message + " WordPress'teki HelpNest menüsünden yeniden deneyin."; }
})();
