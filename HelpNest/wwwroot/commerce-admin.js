async function loadCommerceAdmin() {
  const [policy,returns]=await Promise.all([hnApi('/api/commerce/policy'),hnApi('/api/commerce/returns')]);
  $('#cp-days').value=policy.returnDays; $('#cp-confidence').value=policy.threshold; $('#cp-free').value=policy.freeShipping/100; $('#cp-shipping').value=policy.shipping/100; $('#cp-enabled').checked=policy.returnsEnabled;
  $('#commerce-return-list').innerHTML=returns.map(r=>`<article class="card"><strong>İade #${r.id} · ${esc(r.musteri)} · ${esc(r.karar)}</strong><p>${esc(r.musteri_aciklama)}</p><p>${esc(r.ai_tahmin)} · Güven: %${Math.round(r.guven*100)}</p><details><summary>Politika kontrolü</summary><pre style="white-space:pre-wrap">${esc(r.policy_snapshot)}</pre></details><img data-return-photo="${r.id}" alt="İade ürün görseli" style="max-width:180px;max-height:180px">${r.karar==='INCELEMEDE'?`<div><button data-review="${r.id}" data-decision="ONAYLANDI">Onayla ve bakiyeye iade et</button><button data-review="${r.id}" data-decision="REDDEDILDI">Reddet</button></div>`:''}</article>`).join('')||'<p>İade kaydı yok.</p>';
  for(const img of document.querySelectorAll('[data-return-photo]')) {
    const res=await fetch(`/api/commerce/returns/${img.dataset.returnPhoto}/photo`,{headers:{Authorization:`Bearer ${hnState.token}`}});
    if(res.ok){const url=URL.createObjectURL(await res.blob());img.onload=()=>URL.revokeObjectURL(url);img.src=url;}
  }
}
$('#commerce-refresh').onclick=()=>loadCommerceAdmin().catch(e=>toast(e.message,true));
$('#commerce-bind').onclick=async()=>{try{await hnApi('/api/store/bind-commerce',{method:'POST'});toast('Mağaza widget bağlantısı kaydedildi.');}catch(e){toast(e.message,true);}};
$('#commerce-policy-form').onsubmit=async e=>{e.preventDefault();try{await hnApi('/api/commerce/policy',{method:'PUT',json:{returnDays:Number($('#cp-days').value),threshold:Number($('#cp-confidence').value),freeShipping:Math.round(Number($('#cp-free').value)*100),shipping:Math.round(Number($('#cp-shipping').value)*100),returnsEnabled:$('#cp-enabled').checked}});toast('İşlem politikası kaydedildi.');}catch(err){toast(err.message,true);}};
$('#commerce-return-list').onclick=async e=>{const b=e.target.closest('[data-review]');if(!b)return;b.disabled=true;try{await hnApi(`/api/commerce/returns/${b.dataset.review}/review`,{method:'POST',json:{decision:b.dataset.decision}});await loadCommerceAdmin();}catch(err){toast(err.message,true);}finally{b.disabled=false;}};
$('#policy-pdf-form').onsubmit=async e=>{e.preventDefault();const fd=new FormData();fd.append('file',$('#policy-pdf').files[0]);try{const r=await hnApi('/api/policies/pdf',{method:'POST',body:fd});toast(r.detail);await loadDashboard(false);}catch(err){toast(err.message,true);}};
