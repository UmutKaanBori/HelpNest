async function loadCommerceAdmin() {
  const [policy,returns,connection]=await Promise.all([hnApi('/api/commerce/policy'),hnApi('/api/commerce/returns'),hnApi('/api/store/connection')]);
  $('#store-connector-type').value=connection.connectorType;
  $('#store-api-url').value=connection.apiBaseUrl||'';
  $('#store-credential-ref').value=connection.credentialRef||'';
  updateStoreConnectionFields();
  const platform=connection.connectorType==='woocommerce'?'WooCommerce':'Yerel örnek mağaza';
  const state=connection.status==='error'?`Test başarısız: ${connection.lastError}`:
    connection.status==='not_tested'?'Ayarlar kaydedildi; bağlantı henüz test edilmedi.':
    connection.connectorType==='manav_local'?'Yerel örnek mağaza hazır.':'Bağlantı doğrulandı.';
  $('#store-connection-status').textContent=`${platform} · ${state} Etkin araçlar: ${connection.allowedTools.join(', ')}`;
  $('#cp-days').value=policy.returnDays; $('#cp-confidence').value=policy.threshold; $('#cp-free').value=policy.freeShipping/100; $('#cp-shipping').value=policy.shipping/100; $('#cp-enabled').checked=policy.returnsEnabled;
  $('#commerce-return-list').innerHTML=returns.map(r=>`<article class="card"><strong>İade #${r.id} · ${esc(r.musteri)} · ${esc(r.karar)}</strong><p>${esc(r.musteri_aciklama)}</p><p>${esc(r.ai_tahmin)} · Güven: %${Math.round(r.guven*100)}</p><details><summary>Politika kontrolü</summary><pre style="white-space:pre-wrap">${esc(r.policy_snapshot)}</pre></details><img data-return-photo="${r.id}" alt="İade ürün görseli" style="max-width:180px;max-height:180px">${r.karar==='INCELEMEDE'?`<div><button data-review="${r.id}" data-decision="ONAYLANDI">Onayla ve bakiyeye iade et</button><button data-review="${r.id}" data-decision="REDDEDILDI">Reddet</button></div>`:''}</article>`).join('')||'<p>İade kaydı yok.</p>';
  for(const img of document.querySelectorAll('[data-return-photo]')) {
    const res=await fetch(`/api/commerce/returns/${img.dataset.returnPhoto}/photo`,{headers:{Authorization:`Bearer ${hnState.token}`}});
    if(res.ok){const url=URL.createObjectURL(await res.blob());img.onload=()=>URL.revokeObjectURL(url);img.src=url;}
  }
}
$('#commerce-refresh').onclick=()=>loadCommerceAdmin().catch(e=>toast(e.message,true));
$('#commerce-bind').onclick=async()=>{try{await hnApi('/api/store/bind-commerce',{method:'POST'});toast('Mağaza widget bağlantısı kaydedildi.');}catch(e){toast(e.message,true);}};
function updateStoreConnectionFields(){
  const woo=$('#store-connector-type').value==='woocommerce';
  $('#store-api-url').closest('label').hidden=!woo;
  $('#store-credential-ref').closest('label').hidden=!woo;
  $('#commerce-bind').hidden=woo;
}
$('#store-connector-type').onchange=updateStoreConnectionFields;
$('#store-connection-form').onsubmit=async e=>{
  e.preventDefault();
  try {
    const connectorType=$('#store-connector-type').value;
    await hnApi('/api/store/connection',{method:'POST',json:{connectorType,
      apiBaseUrl:connectorType==='woocommerce'?$('#store-api-url').value:'',
      credentialRef:connectorType==='woocommerce'?$('#store-credential-ref').value:''}});
    await loadCommerceAdmin();toast('Mağaza bağlantısı kaydedildi.');
  } catch(err) {toast(err.message,true);}
};
$('#store-connection-test').onclick=async()=>{
  try {const result=await hnApi('/api/store/connection/test',{method:'POST'});
    $('#store-connection-status').textContent=result.ok?'Bağlantı başarılı.':`Bağlantı hatası: ${result.error}`;
  } catch(err) {toast(err.message,true);}
};
$('#commerce-policy-form').onsubmit=async e=>{e.preventDefault();try{await hnApi('/api/commerce/policy',{method:'PUT',json:{returnDays:Number($('#cp-days').value),threshold:Number($('#cp-confidence').value),freeShipping:Math.round(Number($('#cp-free').value)*100),shipping:Math.round(Number($('#cp-shipping').value)*100),returnsEnabled:$('#cp-enabled').checked}});toast('İşlem politikası kaydedildi.');}catch(err){toast(err.message,true);}};
$('#commerce-return-list').onclick=async e=>{const b=e.target.closest('[data-review]');if(!b)return;b.disabled=true;try{await hnApi(`/api/commerce/returns/${b.dataset.review}/review`,{method:'POST',json:{decision:b.dataset.decision}});await loadCommerceAdmin();}catch(err){toast(err.message,true);}finally{b.disabled=false;}};
$('#policy-pdf-form').onsubmit=async e=>{e.preventDefault();const fd=new FormData();fd.append('file',$('#policy-pdf').files[0]);fd.append('replace',$('#policy-pdf-replace')?.checked?'true':'false');try{const r=await hnApi('/api/policies/pdf',{method:'POST',body:fd});toast(r.detail);$('#policy-pdf-form').reset();await loadDashboard(true);await loadCommerceAdmin();}catch(err){toast(err.message,true);}};
