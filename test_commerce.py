"""Ayrı bir test sunucusunda demo kayıtları oluşturur. URL ve örnek domates görseli gerekir."""
import sys, uuid
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import requests

def run(url, image):
    def post(path, **kwargs):
        return requests.post(url+path,timeout=40,**kwargs)
    account=post("/kayit",json={"username":"test"+uuid.uuid4().hex,"ad":"Test","sifre":"test1234"}).json()
    headers={"Authorization":"Bearer "+account["token"],"Idempotency-Key":uuid.uuid4().hex}
    uid=account["id"]
    def balance():
        return requests.get(url+"/cuzdan",headers=headers).json()["kurus"]
    assert balance()==100000
    order={"kullanici_id":uid,"kalemler":[{"urun_id":1,"adet":1}]}
    def checkout(_):
        return post("/siparis",headers=headers,json=order).json()["siparis_id"]
    with ThreadPoolExecutor(4) as pool:
        assert len(set(pool.map(checkout,range(4))))==1
    assert balance()==95500
    order["kalemler"][0]["adet"]=1000
    assert post("/siparis",headers=headers,json=order).status_code==409
    headers["Idempotency-Key"]=uuid.uuid4().hex
    assert post("/siparis",headers=headers,json=order).status_code==400 and balance()==95500
    orders=requests.get(url+f"/siparisler/{uid}",headers=headers).json()
    assert len(orders)==1
    line=orders[0]["kalemler"][0]["id"]
    def refund():
        return post("/iade",headers=headers,data={"kalem_id":line,"kullanici_id":uid},files={"foto":Path(image).read_bytes()})
    result=refund().json()
    assert result["karar"]=="ONAYLANDI" and balance()==100000
    assert refund().status_code in (400,409) and balance()==100000
    assert requests.get(url+"/iadeler",headers=headers).status_code==403
    ticket=post("/widget/start").json()["ticket"]
    def chat(message):
        return post("/widget/chat",json={"ticket":ticket,"message":message}).json()
    assert "Kaynak" in chat("fatura")[-1]["message"]
    assert "temsilciye" in chat("temsilci")[-1]["message"]
    assert len(chat("selam"))==5
    print("OK: kayıt, bakiye, eşzamanlı tekrar, çatışma, yetersiz bakiye, sipariş, YOLO, tek iade, yetki, politika ve handoff")

if __name__=="__main__":
    run(*sys.argv[1:])
