(() => {
  const $ = selector => document.querySelector(selector);
  const tokenKey = 'helpnest_merchant_session';
  let token = sessionStorage.getItem(tokenKey) || '';

  function showLogin() {
    $('#merchant-login').hidden = false;
    $('#merchant-panel').hidden = true;
  }

  function showPanel() {
    $('#merchant-login').hidden = true;
    $('#merchant-panel').hidden = false;
  }

  function status(message, error = false) {
    const el = $('#merchant-status');
    el.textContent = message;
    el.classList.toggle('error', error);
  }

  async function request(path, method = 'GET', payload) {
    const headers = token ? { Authorization: `Bearer ${token}` } : {};
    if (payload !== undefined) headers['Content-Type'] = 'application/json';
    const response = await fetch(path, {
      method, headers, cache: 'no-store',
      body: payload === undefined ? undefined : JSON.stringify(payload)
    });
    const data = await response.json().catch(() => ({}));
    if (!response.ok) {
      if (response.status === 401 && path !== '/api/auth/login') {
        token = '';
        sessionStorage.removeItem(tokenKey);
        showLogin();
      }
      throw new Error(data.detail || `İstek başarısız: HTTP ${response.status}`);
    }
    return data;
  }

  function platformFields() {
    const woo = $('#merchant-platform').value === 'woocommerce';
    document.querySelectorAll('.merchant-woo-field').forEach(el => { el.hidden = !woo; });
    $('#merchant-url').required = woo;
    $('#merchant-credential-ref').required = woo;
    $('#merchant-bind').hidden = woo;
  }

  async function refresh() {
    const [connection, widget] = await Promise.all([
      request('/api/store/connection'), request('/magaza/widget-durum')
    ]);
    $('#merchant-platform').value = connection.connectorType;
    $('#merchant-url').value = connection.apiBaseUrl || '';
    $('#merchant-credential-ref').value = connection.credentialRef || '';
    platformFields();
    const platform = connection.connectorType === 'woocommerce' ? 'WooCommerce' : 'Yerel örnek mağaza';
    const connectionState = connection.status === 'error' ? `Test hatası: ${connection.lastError}` :
      connection.status === 'not_tested' ? 'Ayarlar kaydedildi; henüz test edilmedi.' :
      connection.connectorType === 'manav_local' ? 'Yerel bağlantı hazır.' : 'API bağlantısı doğrulandı.';
    const widgetState = widget.connected ? 'Widget yerel mağazada etkin.' : 'Widget henüz yerel mağazaya bağlanmadı.';
    status(`${platform}: ${connectionState}\n${widgetState}`,
      connection.status === 'error');
  }

  $('#merchant-login-form').addEventListener('submit', async event => {
    event.preventDefault();
    $('#merchant-login-error').hidden = true;
    try {
      const session = await request('/api/auth/login', 'POST', {
        username: $('#merchant-username').value.trim(),
        password: $('#merchant-password').value
      });
      token = session.token;
      sessionStorage.setItem(tokenKey, token);
      $('#merchant-password').value = '';
      $('#merchant-store-name').textContent = `${session.store.storeName} · Mağaza sahibi: ${session.user.fullName}`;
      showPanel();
      await refresh();
    } catch (error) {
      $('#merchant-login-error').textContent = error.message;
      $('#merchant-login-error').hidden = false;
    }
  });

  $('#merchant-logout').addEventListener('click', async () => {
    try { await request('/api/auth/logout', 'POST'); } catch { /* Oturum yerelde de temizlenir. */ }
    token = '';
    sessionStorage.removeItem(tokenKey);
    showLogin();
  });

  $('#merchant-platform').addEventListener('change', platformFields);
  $('#merchant-bind').addEventListener('click', async () => {
    try {
      await request('/api/store/bind-commerce', 'POST');
      await refresh();
    } catch (error) { status(error.message, true); }
  });

  $('#merchant-test').addEventListener('click', async () => {
    try {
      const result = await request('/api/store/connection/test', 'POST');
      await refresh();
      if (!result.ok) status(`Bağlantı testi başarısız: ${result.error}`, true);
    } catch (error) { status(error.message, true); }
  });

  $('#merchant-connection-form').addEventListener('submit', async event => {
    event.preventDefault();
    try {
      const connectorType = $('#merchant-platform').value;
      await request('/api/store/connection', 'POST', {
        connectorType,
        apiBaseUrl: connectorType === 'woocommerce' ? $('#merchant-url').value.trim() : '',
        credentialRef: connectorType === 'woocommerce' ? $('#merchant-credential-ref').value.trim() : ''
      });
      await refresh();
    } catch (error) { status(error.message, true); }
  });

  if (token) { showPanel(); refresh().catch(() => showLogin()); }
  else showLogin();
})();
