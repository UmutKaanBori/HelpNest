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
  if (!['create_return', 'order_address', 'change_address'].includes(action)) { hideTool(); return; }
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

  if (action === 'order_address' || action === 'change_address') {
    $('#tool-title').textContent = action === 'change_address' ? 'Adres değişikliği' : 'Teslimat adresi';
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
  $('#tool-fields').innerHTML = `<p class="tool-step-intro">İade edilecek ürünleri seçin. Her ürün türü için ayrı fotoğraf yükleyin.</p>
    ${lines.map((line) => `<label><input class="tool-return-check" type="checkbox" value="${line.id}"> #${line.sid} · ${esc(line.urun_ad)} × ${line.adet}
      <input class="tool-return-photo" type="file" accept="image/jpeg,image/png" aria-label="${esc(line.urun_ad)} fotoğrafı"></label>`).join('')}
    <label>Ne oldu?<textarea id="tool-description" minlength="5" maxlength="2000" placeholder="Örn: Elmalar çürük geldi." required></textarea></label>
    <span class="small muted">JPEG veya PNG, her fotoğraf en fazla 8 MB.</span>`;
  if (/(çürük|bozuk|hasarlı|yanlış|eksik|kırık|ezik)/i.test(message))
    $('#tool-description').value = message.slice(0, 2000);
  const wanted = message.toLocaleLowerCase('tr-TR');
  const match = lines.find((line) => wanted.includes(line.urun_ad.toLocaleLowerCase('tr-TR')));
  if (match) $('#tool-fields').querySelector(`.tool-return-check[value="${match.id}"]`).checked = true;
  $('#tool-fields').onchange = (event) => {
    if (event.target.matches('.tool-return-photo') && event.target.files?.[0])
      event.target.closest('label').querySelector('.tool-return-check').checked = true;
  };
};

async function runWidgetTool(event) {
  event.preventDefault();
  const submit = $('#tool-submit');
  submit.disabled = true;
  try {
    if (toolState.action === 'order_address' || toolState.action === 'change_address') {
      const address = $('#tool-address').value.trim();
      if (address.length < 10) throw new Error('Teslimat adresi en az 10 karakter olmalı.');
      await syncHelpNestWidget({ message: address });
      hideTool();
    } else if (toolState.action === 'create_return') {
      const selected = [...document.querySelectorAll('.tool-return-check:checked')];
      if (!selected.length) throw new Error('İade edilecek ürünü seçin.');
      if (selected.some((item) => !item.closest('label').querySelector('.tool-return-photo').files?.[0]))
        throw new Error('Her ürün için ayrı fotoğraf yükleyin.');
      await ensureWidgetTicket();
      const outcomes = [];
      for (const item of selected) {
        const file = item.closest('label').querySelector('.tool-return-photo').files[0];
        if (!['image/jpeg', 'image/png'].includes(file.type) || file.size > 8 * 1024 * 1024) {
          outcomes.push(`${item.closest('label').textContent.trim()}: JPEG/PNG, en fazla 8 MB gerekli.`);
          continue;
        }
        const form = new FormData();
        form.append('kalem_id', item.value);
        form.append('aciklama', $('#tool-description').value);
        form.append('foto', file);
        form.append('ticketId', state.supportTicket);
        try {
          const result = await api('/iade', { method: 'POST', body: form });
          outcomes.push(result.aciklama);
          if (result.ticketId) { state.supportTicket = result.ticketId; sessionStorage.setItem('helpnestStoreTicket', result.ticketId); }
        } catch (error) { outcomes.push(error.message); }
      }
      hideTool();
      await refreshWallet();
      await syncHelpNestWidget();
      toast(outcomes.join(' '));
    }
  } catch (error) {
    toolResult(error.message);
    submit.disabled = false;
  }
}

$('#widget-tool-form').onsubmit = runWidgetTool;
$('#tool-close').onclick = hideTool;
