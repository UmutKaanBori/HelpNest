import logging
import shutil
import time
import uuid
from pathlib import Path

from fastapi import FastAPI, File, Form, Header, HTTPException, Request, UploadFile
from fastapi.responses import FileResponse, HTMLResponse, JSONResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel

from backend import commerce, database, vision
from backend.auth import create_session, sessions

from . import passkeys, support

PROJECT_ROOT = Path(__file__).resolve().parents[1]
UPLOADS_DIR = PROJECT_ROOT / "uploads"
UPLOADS_DIR.mkdir(exist_ok=True)
WEB_DIR = PROJECT_ROOT / "frontend_web"
WEB_DIR.mkdir(exist_ok=True)

database.tablolari_olustur()

app = FastAPI(title="Online Manav API", lifespan=commerce.lifespan)
app.include_router(support.router)
app.include_router(passkeys.router)
app.mount("/static", StaticFiles(directory=str(WEB_DIR)), name="static")

PUBLIC_PATHS = {
    "/",
    "/kayit",
    "/giris",
    "/saglik",
    "/urunler",
    "/docs",
    "/openapi.json",
    "/widget.js",
    "/destek",
    "/passkey",
    "/passkey/giris/baslat",
    "/passkey/giris/tamamla",
}


@app.middleware("http")
async def protect(req: Request, next_handler):
    path = req.url.path
    is_public = (
        path in PUBLIC_PATHS
        or path.startswith("/widget/")
        or path.startswith("/static/")
    )
    if not is_public:
        token = req.headers.get("authorization", "").removeprefix("Bearer ")
        user, expires = sessions.get(token, (None, 0))
        if not user or expires < time.monotonic():
            return JSONResponse({"detail": "Oturum açın."}, 401)
        req.state.user = user
        is_admin_route = (
            path == "/iadeler"
            or path.endswith("/karar")
            or path.startswith("/yonetim/")
        )
        if is_admin_route and user.get("rol") != "admin":
            return JSONResponse(
                {"detail": "Bu alan yalnızca site sahibi (yönetici) içindir."},
                403,
            )
        if path.startswith(("/siparisler/", "/iadelerim/")) and path.split("/")[-1] != str(user["id"]):
            return JSONResponse({"detail": "Erişim reddedildi."}, 403)
    return await next_handler(req)


@app.get("/", response_class=HTMLResponse)
def index():
    index_file = WEB_DIR / "index.html"
    if not index_file.exists():
        return HTMLResponse("<h1>Taze Manav</h1><p>Arayüz dosyası bulunamadı.</p>")
    return FileResponse(index_file)


@app.get("/saglik")
def saglik():
    return {"durum": "hazir", "model": vision.MODEL_PATH.name}


@app.get("/me")
def me(request: Request):
    u = request.state.user
    with database.baglan() as db:
        pk_count = db.execute(
            "SELECT count(*) FROM passkeys WHERE uid=?",
            (u["id"],),
        ).fetchone()[0]
    return {**u, "passkey_sayisi": pk_count}


@app.post("/cikis")
def logout(request: Request):
    token = request.headers.get("authorization", "").removeprefix("Bearer ")
    sessions.pop(token, None)
    return {"ok": True}


# ---------- Gelen veri şekilleri ----------
class KayitIstegi(BaseModel):
    ad: str
    email: str = ""
    username: str = ""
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


class UrunEkleIstegi(BaseModel):
    ad: str
    emoji: str = "🥬"
    kategori: str = "Sebze"
    fiyat: float
    sinif_anahtari: str = ""


class UrunGuncelleIstegi(BaseModel):
    ad: str | None = None
    emoji: str | None = None
    kategori: str | None = None
    fiyat: float | None = None
    sinif_anahtari: str | None = None


# ---------- Kullanıcı ----------
@app.post("/kayit")
def kayit(istek: KayitIstegi):
    if len(istek.sifre) < 6:
        raise HTTPException(400, "Şifre en az 6 karakter olmalı.")
    login = (istek.username or istek.email).strip()
    if not istek.ad.strip() or len(login) < 3:
        raise HTTPException(400, "Ad ve en az üç karakterli kullanıcı adı girin.")
    kullanici = database.kayit_ol(istek.ad.strip(), login, istek.sifre)
    if not kullanici:
        raise HTTPException(400, "Bu kullanıcı adı zaten kayıtlı.")
    return create_session(kullanici, passkey=False, auth_method="password")


@app.post("/giris")
def giris(istek: GirisIstegi):
    kullanici = database.giris_yap(istek.email, istek.sifre)
    if not kullanici:
        raise HTTPException(401, "E-posta veya şifre hatalı.")
    return create_session(kullanici, passkey=False, auth_method="password")


# ---------- Mağaza ----------
@app.get("/urunler")
def urunler():
    return database.urunleri_getir()


@app.post("/siparis")
def siparis(
    istek: SiparisIstegi,
    request: Request,
    idempotency_key: str = Header(min_length=1, max_length=128),
):
    return commerce.call(
        "order",
        uid=request.state.user["id"],
        key=idempotency_key,
        kalemler=[k.model_dump() for k in istek.kalemler],
    )


@app.get("/cuzdan")
def cuzdan(request: Request):
    return commerce.call("balance", uid=request.state.user["id"])


@app.get("/siparisler/{kullanici_id}")
def siparisler(kullanici_id: int):
    return database.siparisleri_getir(kullanici_id)


# ---------- İade ----------
@app.post("/iade")
def iade(
    request: Request,
    kalem_id: int = Form(...),
    kullanici_id: int = Form(...),
    foto: UploadFile = File(...),
):
    kullanici_id = request.state.user["id"]
    k = database.kalemi_getir(kalem_id)
    if not k or k["kullanici_id"] != kullanici_id:
        raise HTTPException(404, "Sipariş kalemi bulunamadı.")
    if database.iade_var_mi(kalem_id):
        raise HTTPException(400, "Bu ürün için zaten iade talebi açılmış.")

    yol = UPLOADS_DIR / f"{uuid.uuid4().hex}.jpg"
    with open(yol, "wb") as f:
        shutil.copyfileobj(foto.file, f)

    key = k["sinif_anahtari"] or {
        "Elma": "apple",
        "Muz": "banana",
        "Salatalık": "cucumber",
        "Biber": "bellpepper",
        "Patates": "potato",
    }.get(k["urun_ad"], "")

    if key == "":
        sinif, guven = "model desteklemiyor", 0.0
    else:
        try:
            sinif, guven = vision.tahmin_et(yol)
        except Exception as hata:
            logging.exception("Görsel analizi başarısız, kalem %s", kalem_id)
            yol.unlink(missing_ok=True)
            raise HTTPException(
                422,
                "Görsel analiz edilemedi. Geçerli bir görsel yükleyin.",
            ) from hata

    result = commerce.call(
        "refund",
        uid=kullanici_id,
        line=kalem_id,
        photo=str(yol),
        expected=key,
        label=sinif,
        confidence=guven,
    )
    return {"tahmin": sinif, "guven": guven, **result}


@app.get("/iadelerim/{kullanici_id}")
def iadelerim(kullanici_id: int):
    rows = database.iadelerim_getir(kullanici_id)
    for r in rows:
        r["foto_adi"] = Path(r["foto_yolu"]).name if r.get("foto_yolu") else ""
    return rows


@app.get("/iade-foto/{filename}")
def iade_foto(filename: str, request: Request):
    safe_name = Path(filename).name
    if not safe_name or safe_name != filename:
        raise HTTPException(400, "Geçersiz dosya adı.")
    file_path = UPLOADS_DIR / safe_name
    if not file_path.is_file():
        raise HTTPException(404, "Görsel bulunamadı.")
    user = request.state.user
    if user.get("rol") != "admin":
        with database.baglan() as db:
            owned = db.execute(
                """
                SELECT 1
                FROM iadeler i
                JOIN siparis_kalemleri k ON k.id = i.kalem_id
                JOIN siparisler s ON s.id = k.siparis_id
                WHERE s.kullanici_id = ? AND (i.foto_yolu LIKE ? OR i.foto_yolu = ?)
                """,
                (user["id"], f"%{safe_name}", str(file_path)),
            ).fetchone()
        if not owned:
            raise HTTPException(403, "Erişim reddedildi.")
    return FileResponse(file_path)


# ---------- Yönetici ----------
@app.get("/iadeler")
def iadeler():
    rows = database.tum_iadeler()
    for r in rows:
        r["foto_adi"] = Path(r["foto_yolu"]).name if r.get("foto_yolu") else ""
    return rows


@app.post("/iade/{iade_id}/karar")
def iade_karar(iade_id: int, karar: str = Form(...)):
    if karar not in ("ONAYLANDI", "REDDEDILDI"):
        raise HTTPException(400, "Geçersiz karar.")
    with database.baglan() as db:
        row = db.execute(
            """
            SELECT i.kalem_id, s.kullanici_id
            FROM iadeler i
            JOIN siparis_kalemleri k ON k.id = i.kalem_id
            JOIN siparisler s ON s.id = k.siparis_id
            WHERE i.id = ?
            """,
            (iade_id,),
        ).fetchone()
    if not row:
        raise HTTPException(404, "İade bulunamadı")
    commerce.call("review", uid=row[1], line=row[0], decision=karar)
    return {"ok": True}


@app.get("/yonetim/siparisler")
def yonetim_siparisler():
    return database.tum_siparisler()


@app.post("/yonetim/urun")
def yonetim_urun_ekle(istek: UrunEkleIstegi):
    if not istek.ad.strip() or istek.fiyat <= 0:
        raise HTTPException(400, "Geçerli ürün adı ve pozitif fiyat girin.")
    return database.urun_ekle(
        istek.ad.strip(),
        istek.emoji.strip() or "🥬",
        istek.kategori.strip() or "Sebze",
        round(istek.fiyat, 2),
        istek.sinif_anahtari.strip().lower(),
    )


@app.patch("/yonetim/urun/{urun_id}")
def yonetim_urun_guncelle(urun_id: int, istek: UrunGuncelleIstegi):
    if istek.fiyat is not None and istek.fiyat <= 0:
        raise HTTPException(400, "Fiyat 0'dan büyük olmalı.")
    updated = database.urun_guncelle(
        urun_id,
        fiyat=round(istek.fiyat, 2) if istek.fiyat is not None else None,
        ad=istek.ad.strip() if istek.ad is not None else None,
        emoji=istek.emoji.strip() if istek.emoji is not None else None,
        kategori=istek.kategori.strip() if istek.kategori is not None else None,
        sinif_anahtari=istek.sinif_anahtari.strip().lower() if istek.sinif_anahtari is not None else None,
    )
    if not updated:
        raise HTTPException(404, "Ürün bulunamadı.")
    return updated
