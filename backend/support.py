import secrets
import re
from fastapi import APIRouter, HTTPException
from fastapi.responses import HTMLResponse, Response
from .database import baglan
from .retrieval import retrieve

router=APIRouter()
with baglan() as db:
    db.executescript("""
    CREATE TABLE IF NOT EXISTS topics(id TEXT PRIMARY KEY,state TEXT DEFAULT 'AI',rating INTEGER);
    CREATE TABLE IF NOT EXISTS messages(id INTEGER PRIMARY KEY,topic TEXT,who TEXT,message TEXT,category TEXT);
    CREATE TABLE IF NOT EXISTS policies(id INTEGER PRIMARY KEY,title TEXT UNIQUE, keywords TEXT,answer TEXT);
    """)
    db.executemany("INSERT OR IGNORE INTO policies(title,keywords,answer) VALUES(?,?,?)",[
        ("İade başvurusu","fatura fotoğraf iade başvuru","İade Talebi ekranında sipariş kaleminizi seçip ürün fotoğrafını yükleyin. Fatura gerekmez."),
        ("Cüzdana geri ödeme","cüzdan bakiye geri ödeme","Onaylanan iadenin tutarı demo cüzdanınıza aktarılır.")])

def tokens(text):
    return set(re.findall(r"\w+",text.lower().replace("i̇","i")))

@router.post("/widget/start")
def start():
    key=secrets.token_urlsafe(32)
    with baglan() as db: db.execute("INSERT INTO topics(id) VALUES(?)",(key,))
    return {"ticket":key}

@router.post("/widget/chat")
def chat(body:dict):
    key=body.get("ticket","")
    with baglan() as db:
        topic=db.execute("SELECT * FROM topics WHERE id=?",(key,)).fetchone()
        if not topic: raise HTTPException(404)
        msg=str(body.get("message","")).strip()[:2000]
        if msg:
            if topic["state"] in ("Çözüldü","Temsilci kapattı"):
                raise HTTPException(409,"Görüşme kapatıldı.")
            words=tokens(msg)
            category=next((c for c,keys in [("Kargo","kargo teslimat"),("İptal","iptal"),("İade","iade fatura"),("Ödeme","ödeme cüzdan bakiye"),("Teknik Sorun","hata teknik")] if any(w.startswith(k) for w in words for k in tokens(keys))),"Diğer")
            db.execute("INSERT INTO messages(topic,who,message,category) VALUES(?,'Müşteri',?,?)",(key,msg,category))
            if topic["state"]=="AI":
                transfer=any(w.startswith(("temsilci","yetkili")) or w=="insan" for w in words)
                policy=None if transfer else retrieve(msg,db.execute("SELECT * FROM policies"))
                if policy:
                    answer=policy["answer"]+" (Kaynak: "+policy["title"]+")"
                else:
                    db.execute("UPDATE topics SET state='Temsilci' WHERE id=?",(key,))
                    answer="Görüşmeniz mesaj geçmişiyle temsilciye aktarıldı."
                db.execute("INSERT INTO messages(topic,who,message,category) VALUES(?,'Asistan',?,?)",(key,answer,category))
        rating=body.get("rating")
        if body.get("resolved") and topic["state"]=="AI":
            db.execute("UPDATE topics SET state='Çözüldü' WHERE id=?",(key,))
        if rating in (1,2,3,4,5) and topic["state"] in ("Çözüldü","Temsilci","Temsilci kapattı"):
            db.execute("UPDATE topics SET rating=? WHERE id=?",(rating,key))
        return [dict(r) for r in db.execute("SELECT who,message,category FROM messages WHERE topic=? ORDER BY id",(key,))]

@router.post("/widget/status")
def status(body:dict):
    with baglan() as db:
        row=db.execute("SELECT state,rating FROM topics WHERE id=?",(body.get("ticket",""),)).fetchone()
        if not row: raise HTTPException(404)
        return dict(row)

@router.post("/yonetim/kapat")
def close(body:dict):
    with baglan() as db:
        if db.execute("UPDATE topics SET state='Temsilci kapattı' WHERE id=? AND state='Temsilci'",(body.get("ticket",""),)).rowcount!=1: raise HTTPException(409)
        db.execute("INSERT INTO messages(topic,who,message) VALUES(?,'Temsilci','Görüşme kapatıldı.')",(body["ticket"],))
    return {"ok":True}

@router.get("/yonetim/destek")
def dashboard():
    with baglan() as db:
        summary=db.execute("SELECT count(*) AS gorusme, count(CASE WHEN state='Çözüldü' THEN 1 END) AS cozulen,count(CASE WHEN state IN ('Temsilci','Temsilci kapattı') THEN 1 END) AS aktarilan, avg(rating) AS ortalama, count(rating) AS oy FROM topics WHERE EXISTS(SELECT 1 FROM messages WHERE topic=topics.id)").fetchone()
        return {"ozet":dict(summary),"kuyruk":[dict(t,gecmis=[dict(m) for m in db.execute("SELECT who,message,category FROM messages WHERE topic=? ORDER BY id",(t["id"],))]) for t in db.execute("SELECT * FROM topics WHERE state='Temsilci'")]}

@router.get("/yonetim/politikalar")
def list_policies():
    with baglan() as db:
        rows = db.execute("SELECT id, title, keywords, answer FROM policies ORDER BY id DESC").fetchall()
    return [dict(r) for r in rows]

@router.post("/yonetim/politika")
def save_policy(body:dict):
    with baglan() as db:
        db.execute("INSERT INTO policies(title,keywords,answer) VALUES(?,?,?) ON CONFLICT(title) DO UPDATE SET keywords=excluded.keywords,answer=excluded.answer",(body["title"],body["terms"],body["text"]))
    return {"ok":True}

@router.delete("/yonetim/politika/{policy_id}")
def delete_policy(policy_id: int):
    with baglan() as db:
        cur = db.execute("DELETE FROM policies WHERE id=?", (policy_id,))
        db.commit()
    if cur.rowcount == 0:
        raise HTTPException(404, "Politika bulunamadı.")
    return {"ok": True}

@router.post("/yonetim/yanit")
def reply(body:dict):
    with baglan() as db:
        if not db.execute("SELECT 1 FROM topics WHERE id=? AND state='Temsilci'",(body["ticket"],)).fetchone(): raise HTTPException(404)
        db.execute("INSERT INTO messages(topic,who,message) VALUES(?,'Temsilci',?)",(body["ticket"],body["message"][:2000]))
    return {"ok":True}

@router.get("/widget.js")
def widget():
    return Response("""(()=>{const f=document.createElement('iframe');f.title='Manav destek';f.src=new URL('/destek',document.currentScript.src);Object.assign(f.style,{width:'min(350px,95vw)',height:'360px',border:'1px solid #888'});document.currentScript.after(f)})();""",media_type="application/javascript")

@router.get("/destek",response_class=HTMLResponse)
def support_page():
    return """<meta charset=utf-8><meta name=color-scheme content="light dark"><style>body{font:16px system-ui}#log{height:165px;overflow:auto;white-space:pre-wrap}</style><h2>Manav destek</h2><div id=log aria-live=polite></div><form><input id=q required maxlength=2000 aria-label=Mesaj><button>Gönder</button></form><label>AI yanıtlarından memnuniyet <select id=rate><option>Seçin</option><option>1</option><option>2</option><option>3</option><option>4</option><option>5</option></select></label><script>
    let ticket;async function post(path,data){let r=await fetch('/widget/'+path,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)});if(!r.ok)throw Error('Destek bağlantısı kesildi.');return r.json()}
    async function update(data={}){if(!ticket)return;let rows=await post('chat',{ticket,...data});log.textContent=rows.map(x=>x.who+': '+x.message).join('\\n');log.scrollTop=log.scrollHeight;
    const state=await post('status',{ticket});rate.parentElement.hidden=state.state==='AI';rate.value=state.rating||'Seçin';resolved.hidden=state.state!=='AI'||!rows.length;q.disabled=['Çözüldü','Temsilci kapattı'].includes(state.state);document.forms[0].querySelector('button').disabled=q.disabled}
    const resolved=document.createElement('button');resolved.textContent='Sorunum çözüldü';resolved.onclick=async()=>{await update({resolved:true});q.disabled=true;resolved.disabled=true};document.body.append(resolved);
    const fresh=document.createElement('button');fresh.textContent='Yeni görüşme';fresh.onclick=()=>{sessionStorage.removeItem('manavTicket');location.reload()};document.body.append(fresh);
    async function init(){ticket=sessionStorage.manavTicket;if(!ticket){ticket=(await post('start',{})).ticket;sessionStorage.manavTicket=ticket}await update()}init().catch(e=>log.textContent=e.message);
    document.forms[0].onsubmit=async e=>{e.preventDefault();await update({message:q.value});q.value=''};rate.onchange=()=>update({rating:Number(rate.value)});setInterval(()=>update().catch(e=>log.textContent=e.message),4000)</script>"""
