/* Authenticated commerce tools share the current support conversation. */
const toolState = { key: '', signature: '', quote: null, photoUrl: null };
function clearToolPhotoPreview() {
  if (toolState.photoUrl) URL.revokeObjectURL(toolState.photoUrl);
  toolState.photoUrl = null;
}
function commerceKey(payload) {
  const signature=JSON.stringify(payload);
  if(toolState.signature!==signature) { toolState.signature=signature; toolState.key=crypto.randomUUID(); }
  return toolState.key;
}
async function callTool(name,body={}) {
  await ensureWidgetTicket();
  const payload={...body,ticketId:state.supportTicket};
  return api(`/magaza/widget/tools/${name}`,{method:'POST',headers:{'Idempotency-Key':commerceKey({name,...payload})},json:payload});
}
function toolResult(message) { $('#tool-result').textContent=message; }
function cartItems() { return Object.entries(state.cart).filter(([,n])=>n>0).map(([id,n])=>({urun_id:Number(id),adet:Number(n)})); }
async function showTool() {
  const action=$('#widget-tool').value;
  clearToolPhotoPreview();
  $('#tool-fields').innerHTML=''; toolResult(''); toolState.quote=null;
  $('.widget-tools').classList.toggle('return-active',action==='create_return');
  $('.widget-tools summary').textContent=action==='create_return'?'İade talebi · fotoğraf yükleyin':'Sipariş, iade ve hesap işlemleri';
  $('#tool-submit').textContent=action==='create_return'?'İade talebini gönder':'Uygula';
  const fields=$('#tool-fields');
  if(action==='create_order') {
    const items=cartItems();
    if(!items.length) {toolResult('Önce katalogdan ürünleri sepetinize ekleyin.');return;}
    const quote=await callTool('quote_order',{kalemler:items}); toolState.quote={...quote,items};
    fields.innerHTML=`<p>Ürünler: ${formatTL(quote.subtotal/100)} · Kargo: ${formatTL(quote.shipping/100)}<br><strong>Ödenecek: ${formatTL(quote.total/100)}</strong></p>${quote.remaining>0?`<p>Ücretsiz kargo için ${formatTL(quote.remaining/100)} kaldı.</p>`:'<p>Kargo ücretsiz.</p>'}<div id="tool-suggestions"></div><label class="check" style="flex-direction:row"><input id="tool-confirm" type="checkbox" required> Toplamın bakiyemden düşülmesini onaylıyorum.</label>`;
    $('#tool-suggestions').innerHTML=quote.suggestions.map(s=>`<button type="button" class="btn btn-sm" data-suggest="${s.urun_id}" data-quantity="${s.adet}">${esc(s.ad)} × ${s.adet} ekle (${formatTL(s.ek_tutar_kurus/100)})</button>`).join('');
    $('#tool-suggestions').onclick=async e=>{const b=e.target.closest('[data-suggest]');if(!b)return;state.cart[b.dataset.suggest]=(state.cart[b.dataset.suggest]||0)+Number(b.dataset.quantity);saveCart();try{await showTool();}catch(err){toolResult(err.message);}};
  }
  if(action==='create_return'||action==='cancel_order'||action==='change_address') {
    const orders=await callTool('orders');
    if(action==='create_return') {
      const lines=orders.filter(s=>s.durum!=='IPTAL').flatMap(s=>s.kalemler.filter(k=>!k.iade_durumu||k.iade_durumu==='VAZGECILDI').map(k=>({...k,sid:s.id})));
      fields.innerHTML=`<p class="tool-step-intro">İade için ürünü seçin, sorunu anlatın ve fotoğrafını yükleyin.</p><label>1. İade edilecek ürün<select id="tool-line" required>${lines.map(k=>`<option value="${k.id}">#${k.sid} · ${esc(k.urun_ad)} × ${k.adet}</option>`).join('')}</select></label><label>2. Ne oldu?<textarea id="tool-description" minlength="5" maxlength="2000" placeholder="Örn: Elmalar çürük geldi." required></textarea></label><label>3. Ürün fotoğrafı (zorunlu)<input id="tool-photo" type="file" accept="image/jpeg,image/png" aria-describedby="tool-photo-hint" required></label><span id="tool-photo-hint" class="small muted">JPEG veya PNG, en fazla 8 MB.</span><div id="tool-photo-preview" class="tool-photo-preview hidden"><img id="tool-photo-image" alt="İade için seçilen fotoğrafın önizlemesi"><span id="tool-photo-name"></span></div>`;
      $('#tool-photo').onchange=()=>{
        clearToolPhotoPreview();
        const file=$('#tool-photo').files?.[0];
        const preview=$('#tool-photo-preview');
        preview.classList.add('hidden');
        if(!file)return;
        if(!['image/jpeg','image/png'].includes(file.type)||file.size>8*1024*1024){
          $('#tool-photo').value='';
          toolResult('JPEG veya PNG biçiminde, en fazla 8 MB bir fotoğraf seçin.');
          return;
        }
        toolResult('');
        toolState.photoUrl=URL.createObjectURL(file);
        $('#tool-photo-image').src=toolState.photoUrl;
        $('#tool-photo-name').textContent=file.name;
        preview.classList.remove('hidden');
      };
      $('#tool-submit').disabled=!lines.length;
      if(!lines.length)toolResult('İade edilebilecek sipariş kalemi yok.');
    } else {
      $('#tool-submit').disabled=false;
      fields.innerHTML=`<label>Sipariş<select id="tool-order">${action==='change_address'?'<option value="0">Hesabın teslimat adresi</option>':''}${orders.filter(s=>s.durum==='HAZIRLANIYOR').map(s=>`<option value="${s.id}">#${s.id} · ${formatTL(s.toplam)}</option>`).join('')}</select></label>`;
      if(action==='change_address')fields.innerHTML+='<label>Yeni teslimat adresi<textarea id="tool-address" minlength="10" maxlength="1000" required></textarea></label>';
    }
  }
  if(action==='cancel_return') {
    const returns=await callTool('returns');
    fields.innerHTML=`<label>Bekleyen iade<select id="tool-return" required>${returns.filter(r=>r.karar==='INCELEMEDE').map(r=>`<option value="${r.id}">#${r.id} · ${esc(r.urun_ad)}</option>`).join('')}</select></label>`;
  }
  if(action!=='create_return')$('#tool-submit').disabled=false;
}
async function runWidgetTool(e) {
  e.preventDefault(); const button=$('#tool-submit'); button.disabled=true;
  try {
    const action=$('#widget-tool').value; let result;
    if(action==='create_return') {
      const file=$('#tool-photo').files[0];
      if(!file||!['image/jpeg','image/png'].includes(file.type)||file.size>8*1024*1024)
        throw new Error('JPEG veya PNG biçiminde, en fazla 8 MB bir ürün fotoğrafı yükleyin.');
      await ensureWidgetTicket(); const fd=new FormData(); fd.append('kalem_id',$('#tool-line').value); fd.append('aciklama',$('#tool-description').value); fd.append('foto',file);fd.append('ticketId',state.supportTicket);
      result=await api('/iade',{method:'POST',body:fd});
      if(result.ticketId){state.supportTicket=result.ticketId;sessionStorage.setItem('helpnestStoreTicket',result.ticketId);}
      clearToolPhotoPreview();
      await showTool();
      toolResult(result.aciklama);
    } else {
      let body={};
      if(action==='create_order') {
        if(!toolState.quote||!$('#tool-confirm')?.checked)throw new Error('Önce sepet toplamını onaylayın.');
        body={kalemler:toolState.quote.items,expectedTotal:toolState.quote.total,confirmed:true};
      }
      if(action==='cancel_order')body={orderId:Number($('#tool-order').value)};
      if(action==='change_address')body={orderId:Number($('#tool-order').value),address:$('#tool-address').value};
      if(action==='cancel_return')body={returnId:Number($('#tool-return').value)};
      result=await callTool(action,body);
      if(action==='account')toolResult(`${result.account.ad}\n${result.account.email}\nAdres: ${result.account.adres||'Henüz kayıtlı değil'}\nBakiye: ${formatTL(result.kurus/100)}`);
      else if(action==='orders')toolResult(result.map(s=>`#${s.id} · ${s.durum} · ${formatTL(s.toplam)}\n${s.kalemler.map(k=>`${k.urun_ad} × ${k.adet}`).join(', ')}`).join('\n\n')||'Sipariş yok.');
      else if(action==='returns')toolResult(result.map(r=>`#${r.id} · ${r.urun_ad} · ${r.karar}\n${r.aciklama}`).join('\n\n')||'İade yok.');
      else toolResult(result.message||'İşlem tamamlandı.');
      if(action==='create_order'){state.cart={};saveCart();toolState.quote=null;document.getElementById("tool-fields").innerHTML="";}
    }
    await refreshWallet(); await syncHelpNestWidget();
  } catch(err) {toolResult(err.message); await syncHelpNestWidget().catch(()=>{});} finally {
    button.disabled=$('#widget-tool').value==='create_return'&&!$('#tool-line')?.options.length;
  }
}
$('#widget-tool').onchange=()=>showTool().catch(err=>toolResult(err.message));
$('#widget-tool-form').onsubmit=runWidgetTool;


