import os, shutil, uuid
from fastapi import FastAPI, UploadFile, File, Form, HTTPException
from pydantic import BaseModel
from ultralytics import YOLO
from backend import database

app = FastAPI(title="Online Manav API")
os.makedirs("uploads", exist_ok=True)
database.tablolari_olustur()

model = YOLO("model/best.pt")   # model bir kere yüklenir, her istekte yeniden yüklenmez
GUVEN_ESIGI = 0.80

# ---------- Gelen veri şekilleri ----------
class KayitIstegi(BaseModel):
    ad: str
    email: str
    sifre: str

class GirisIstegi(BaseModel):
    email: str
    sifre: str

class Kalem(BaseModel):
    urun_id: int
    adet: int

class SiparisIstegi(BaseModel):
    kullanici_id: int
    kalemler: list[Kalem]

# ---------- İade karar kuralları ----------
def karar_ver(sinif, guven, beklenen_urun):
    urun = sinif.replace("rotten", "").replace("fresh", "")
    if guven < GUVEN_ESIGI:
        return "INCELEMEDE", "Yapay zeka yeterince emin değil, yetkili inceleyecek."
    if urun != beklenen_urun:
        return "REDDEDILDI", "Fotoğraftaki ürün sipariş edilen ürünle uyuşmuyor."
    if sinif.startswith("rotten"):
        return "ONAYLANDI", "Ürün hasarlı tespit edildi."
    return "REDDEDILDI", "Ürün sağlam görünüyor."

# ---------- Kullanıcı ----------
@app.post("/kayit")
def kayit(istek: KayitIstegi):
    if len(istek.sifre) < 6:
        raise HTTPException(400, "Şifre en az 6 karakter olmalı.")
    if not istek.ad.strip() or "@" not in istek.email:
        raise HTTPException(400, "Ad ve geçerli bir e-posta girin.")
    kullanici = database.kayit_ol(istek.ad.strip(), istek.email, istek.sifre)
    if not kullanici:
        raise HTTPException(400, "Bu e-posta zaten kayıtlı.")
    return kullanici

@app.post("/giris")
def giris(istek: GirisIstegi):
    kullanici = database.giris_yap(istek.email, istek.sifre)
    if not kullanici:
        raise HTTPException(401, "E-posta veya şifre hatalı.")
    return kullanici

# ---------- Mağaza ----------
@app.get("/urunler")
def urunler():
    return database.urunleri_getir()

@app.post("/siparis")
def siparis(istek: SiparisIstegi):
    sid = database.siparis_olustur(istek.kullanici_id, [k.model_dump() for k in istek.kalemler])
    if not sid:
        raise HTTPException(400, "Sipariş oluşturulamadı.")
    return {"siparis_id": sid}

@app.get("/siparisler/{kullanici_id}")
def siparisler(kullanici_id: int):
    return database.siparisleri_getir(kullanici_id)

# ---------- İade ----------
@app.post("/iade")
def iade(kalem_id: int = Form(...), kullanici_id: int = Form(...), foto: UploadFile = File(...)):
    k = database.kalemi_getir(kalem_id)
    if not k or k["kullanici_id"] != kullanici_id:
        raise HTTPException(404, "Sipariş kalemi bulunamadı.")
    if database.iade_var_mi(kalem_id):
        raise HTTPException(400, "Bu ürün için zaten iade talebi açılmış.")

    yol = f"uploads/{uuid.uuid4().hex}.jpg"
    with open(yol, "wb") as f:
        shutil.copyfileobj(foto.file, f)

    if k["sinif_anahtari"] == "":
        # Model bu ürünü tanımıyor: karar insana kalır
        sinif, guven = "model desteklemiyor", 0.0
        karar, aciklama = "INCELEMEDE", "Bu ürün için yapay zeka desteği yok, yetkili inceleyecek."
    else:
        sonuc = model.predict(yol, verbose=False)[0]
        sinif = model.names[sonuc.probs.top1]
        guven = sonuc.probs.top1conf.item()
        karar, aciklama = karar_ver(sinif, guven, k["sinif_anahtari"])

    database.iade_kaydet(kalem_id, yol, sinif, guven, karar, aciklama)
    return {"tahmin": sinif, "guven": guven, "karar": karar, "aciklama": aciklama}

@app.get("/iadelerim/{kullanici_id}")
def iadelerim(kullanici_id: int):
    return database.iadelerim_getir(kullanici_id)

# ---------- Yönetici ----------
@app.get("/iadeler")
def iadeler():
    return database.tum_iadeler()

@app.post("/iade/{iade_id}/karar")
def iade_karar(iade_id: int, karar: str = Form(...)):
    if karar not in ("ONAYLANDI", "REDDEDILDI"):
        raise HTTPException(400, "Geçersiz karar.")
    database.iade_karari_guncelle(iade_id, karar)
    return {"ok": True}