/* Sohbetin istediği tek işlem adımını gösterir; müşteri işlem menüsü seçmez. */
const toolState = { action: '', photoUrl: null };

function clearToolPhotoPreview() {
  if (toolState.photoUrl) URL.revokeObjectURL(toolState.photoUrl);
  toolState.photoUrl = null;
}

function hideTool() {
  clearToolPhotoPreview();
  toolState.action = '';
  document.querySelector('.widget-tools').classList.add('hidden');
  $('#widget-tool-form').reset();
  $('#tool-fields').innerHTML = '';
  $('#tool-result').textContent = '';
}

function toolResult(message) { $('#tool-result').textContent = message; }

async function showTool(action, message = '') {
  if (!['create_return', 'order_address'].includes(action)) { hideTool(); return; }
  if (toolState.action === action && !document.querySelector('.widget-tools').classList.contains('hidden')) return;
  clearToolPhotoPreview();
  toolState.action = action;
  const panel = document.querySelector('.widget-tools');
  panel.classList.remove('hidden');
  panel.classList.toggle('return-active', action === 'create_return');
  $('#widget-tool-form').reset();
  $('#tool-fields').innerHTML = '';
  toolResult('');
  const submit = $('#tool-submit');
  submit.disabled = false;

  if (action === 'order_address') {
    $('#tool-title').textContent = 'Teslimat adresi';
    $('#tool-fields').innerHTML = '<label>Adresinizi yazın<textarea id="tool-address" minlength="10" maxlength="1000" placeholder="Mahalle, sokak, kapı no, ilçe / il" required></textarea></label>';
    submit.textContent = 'Adresi sohbete gönder';
    return;
  }

  $('#tool-title').textContent = 'İade için ürün görseli';
  submit.textContent = 'İade talebini gönder';
  const orders = await api('/magaza/widget/tools/orders', { method: 'POST', json: { ticketId: state.supportTicket } });
  const lines = orders.filter((order) => order.durum !== 'IPTAL')
    .flatMap((order) => order.kalemler.filter((line) => !line.iade_durumu || line.iade_durumu === 'VAZGECILDI')
      .map((line) => ({ ...line, sid: order.id })));
  if (!lines.length) {
    $('#tool-fields').innerHTML = '<p class="tool-step-intro">İade edilebilecek sipariş ürünü bulunamadı.</p>';
    submit.disabled = true;
    return;
  }
  $('#tool-fields').innerHTML = `<p class="tool-step-intro">Ürünü seçin, sorunu anlatın ve fotoğrafını yükleyin.</p>
    <label>1. İade edilecek ürün<select id="tool-line" required>${lines.map((line) => `<option value="${line.id}">#${line.sid} · ${esc(line.urun_ad)} × ${line.adet}</option>`).join('')}</select></label>
    <label>2. Ne oldu?<textarea id="tool-description" minlength="5" maxlength="2000" placeholder="Örn: Elmalar çürük geldi." required></textarea></label>
    <label>3. Ürün fotoğrafı (zorunlu)<input id="tool-photo" type="file" accept="image/jpeg,image/png" aria-describedby="tool-photo-hint" required></label>
    <span id="tool-photo-hint" class="small muted">JPEG veya PNG, en fazla 8 MB.</span>
    <div id="tool-photo-preview" class="tool-photo-preview hidden"><img id="tool-photo-image" alt="İade fotoğrafının önizlemesi"><span id="tool-photo-name"></span></div>`;
  if (/(çürük|bozuk|hasarlı|yanlış|eksik|kırık|ezik)/i.test(message))
    $('#tool-description').value = message.slice(0, 2000);
  const wanted = message.toLocaleLowerCase('tr-TR');
  const match = lines.find((line) => wanted.includes(line.urun_ad.toLocaleLowerCase('tr-TR')));
  if (match) $('#tool-line').value = String(match.id);
  $('#tool-photo').onchange = () => {
    clearToolPhotoPreview();
    const file = $('#tool-photo').files?.[0];
    $('#tool-photo-preview').classList.add('hidden');
    if (!file) return;
    if (!['image/jpeg', 'image/png'].includes(file.type) || file.size > 8 * 1024 * 1024) {
      $('#tool-photo').value = '';
      toolResult('JPEG veya PNG biçiminde, en fazla 8 MB bir fotoğraf seçin.');
      return;
    }
    toolResult('');
    toolState.photoUrl = URL.createObjectURL(file);
    $('#tool-photo-image').src = toolState.photoUrl;
    $('#tool-photo-name').textContent = file.name;
    $('#tool-photo-preview').classList.remove('hidden');
  };
};

async function runWidgetTool(event) {
  event.preventDefault();
  const submit = $('#tool-submit');
  submit.disabled = true;
  try {
    if (toolState.action === 'order_address') {
      const address = $('#tool-address').value.trim();
      if (address.length < 10) throw new Error('Teslimat adresi en az 10 karakter olmalı.');
      await syncHelpNestWidget({ message: address });
      hideTool();
    } else if (toolState.action === 'create_return') {
      const file = $('#tool-photo').files?.[0];
      if (!file || !['image/jpeg', 'image/png'].includes(file.type) || file.size > 8 * 1024 * 1024)
        throw new Error('JPEG veya PNG biçiminde, en fazla 8 MB bir ürün fotoğrafı yükleyin.');
      await ensureWidgetTicket();
      const form = new FormData();
      form.append('kalem_id', $('#tool-line').value);
      form.append('aciklama', $('#tool-description').value);
      form.append('foto', file);
      form.append('ticketId', state.supportTicket);
      const result = await api('/iade', { method: 'POST', body: form });
      if (result.ticketId) {
        state.supportTicket = result.ticketId;
        sessionStorage.setItem('helpnestStoreTicket', result.ticketId);
      }
      hideTool();
      await refreshWallet();
      await syncHelpNestWidget();
    }
  } catch (error) {
    toolResult(error.message);
    submit.disabled = false;
  }
}

$('#widget-tool-form').onsubmit = runWidgetTool;
$('#tool-close').onclick = hideTool;
