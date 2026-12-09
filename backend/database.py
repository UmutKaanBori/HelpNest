import sqlite3, hashlib, os
from pathlib import Path
from datetime import datetime

DB = Path(__file__).resolve().parents[1] / "manav_v2.db"

def baglan():
    con = sqlite3.connect(DB)
    con.row_factory = sqlite3.Row   # satırlara sütun adıyla erişmek için
    return con

def simdi():
    return datetime.now().strftime("%Y-%m-%d %H:%M")

# ---------- Şifre güvenliği ----------
def sifre_hashle(sifre, tuz=None):
    # Şifreyi düz yazı olarak saklamıyoruz. Tuz + hash olarak saklıyoruz.
    tuz = tuz or os.urandom(16).hex()
    h = hashlib.pbkdf2_hmac("sha256", sifre.encode(), bytes.fromhex(tuz), 100_000).hex()
    return f"{tuz}${h}"

def sifre_dogru_mu(sifre, kayit):
    tuz = kayit.split("$")[0]
    return sifre_hashle(sifre, tuz) == kayit

# ---------- Tablolar ----------
def tablolari_olustur():
    con = baglan()
    con.executescript("""
    CREATE TABLE IF NOT EXISTS kullanicilar (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        ad TEXT NOT NULL,
        email TEXT NOT NULL UNIQUE,
        sifre TEXT NOT NULL,
        rol TEXT NOT NULL DEFAULT 'musteri'
    );
    CREATE TABLE IF NOT EXISTS urunler (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        ad TEXT NOT NULL,
        emoji TEXT NOT NULL,
        kategori TEXT NOT NULL,
        fiyat REAL NOT NULL,
        sinif_anahtari TEXT NOT NULL DEFAULT ''
    );
    CREATE TABLE IF NOT EXISTS siparisler (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        kullanici_id INTEGER NOT NULL,
        toplam REAL NOT NULL,
        tarih TEXT NOT NULL
    );
    CREATE TABLE IF NOT EXISTS siparis_kalemleri (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        siparis_id INTEGER NOT NULL,
        urun_id INTEGER NOT NULL,
        adet INTEGER NOT NULL,
        birim_fiyat REAL NOT NULL
    );
    CREATE TABLE IF NOT EXISTS iadeler (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        kalem_id INTEGER NOT NULL,
        foto_yolu TEXT NOT NULL,
        ai_tahmin TEXT NOT NULL,
        guven REAL NOT NULL,
        karar TEXT NOT NULL,
        aciklama TEXT,
        tarih TEXT NOT NULL
    );
    """)

    # Ürünler boşsa örnek ürünleri ekle.
    # Son sütun = modelin sınıf adındaki ürün kısmı (rottentomato -> tomato).
    # Model o ürünü bilmiyorsa boş bırak ("").
    if con.execute("SELECT COUNT(*) FROM urunler").fetchone()[0] == 0:
        con.executemany(
            "INSERT INTO urunler (ad, emoji, kategori, fiyat, sinif_anahtari) VALUES (?,?,?,?,?)",
            [("Domates", "🍅", "Sebze", 45.0, "tomato"),
             ("Havuç", "🥕", "Sebze", 25.0, "carrot"),
             ("Salatalık", "🥒", "Sebze", 30.0, ""),
             ("Patates", "🥔", "Sebze", 20.0, ""),
             ("Soğan", "🧅", "Sebze", 18.0, ""),
             ("Biber", "🌶️", "Sebze", 50.0, ""),
             ("Patlıcan", "🍆", "Sebze", 40.0, ""),
             ("Brokoli", "🥦", "Sebze", 55.0, ""),
             ("Portakal", "🍊", "Meyve", 30.0, "orange"),
             ("Elma", "🍎", "Meyve", 35.0, ""),
             ("Muz", "🍌", "Meyve", 60.0, ""),
             ("Limon", "🍋", "Meyve", 40.0, ""),
             ("Üzüm", "🍇", "Meyve", 70.0, ""),
             ("Çilek", "🍓", "Meyve", 90.0, ""),
             ("Karpuz", "🍉", "Meyve", 15.0, "")])

    # Yönetici hesabı yoksa oluştur
    if not con.execute("SELECT 1 FROM kullanicilar WHERE email='admin@manav.com'").fetchone():
        con.execute("INSERT INTO kullanicilar (ad, email, sifre, rol) VALUES (?,?,?,?)",
                    ("Yönetici", "admin@manav.com", sifre_hashle("admin123"), "admin"))
    con.commit()
    con.close()

# ---------- Kullanıcı ----------
def kayit_ol(ad, email, sifre):
    con = baglan()
    clean_email = email.lower().strip()
    try:
        cur = con.execute("INSERT INTO kullanicilar (ad, email, sifre) VALUES (?,?,?)",
                          (ad, clean_email, sifre_hashle(sifre)))
        con.commit()
        return {"id": cur.lastrowid, "ad": ad, "email": clean_email, "rol": "musteri"}
    except sqlite3.IntegrityError:   # aynı e-posta ikinci kez kayıt olursa
        return None
    finally:
        con.close()

def giris_yap(email, sifre):
    con = baglan()
    k = con.execute("SELECT * FROM kullanicilar WHERE email=?", (email.lower().strip(),)).fetchone()
    con.close()
    if k and sifre_dogru_mu(sifre, k["sifre"]):
        return {"id": k["id"], "ad": k["ad"], "email": k["email"], "rol": k["rol"]}
    return None

def kullanici_getir(kullanici_id):
    con = baglan()
    k = con.execute("SELECT id, ad, email, rol FROM kullanicilar WHERE id=?", (kullanici_id,)).fetchone()
    con.close()
    return dict(k) if k else None

# ---------- Ürün ve sipariş ----------
def urunleri_getir():
    con = baglan()
    satirlar = con.execute("SELECT * FROM urunler").fetchall()
    con.close()
    return [dict(s) for s in satirlar]

def siparis_olustur(kullanici_id, kalemler):
    con = baglan()
    toplam, satirlar = 0, []
    for k in kalemler:
        u = con.execute("SELECT fiyat FROM urunler WHERE id=?", (k["urun_id"],)).fetchone()
        if u is None or k["adet"] < 1:
            continue
        # Fiyatı arayüzden almıyoruz, veritabanından okuyoruz (kullanıcı fiyatı değiştiremesin)
        satirlar.append((k["urun_id"], k["adet"], u["fiyat"]))
        toplam += u["fiyat"] * k["adet"]
    if not satirlar:
        con.close()
        return None
    cur = con.execute("INSERT INTO siparisler (kullanici_id, toplam, tarih) VALUES (?,?,?)",
                      (kullanici_id, toplam, simdi()))
    sid = cur.lastrowid
    con.executemany(
        "INSERT INTO siparis_kalemleri (siparis_id, urun_id, adet, birim_fiyat) VALUES (?,?,?,?)",
        [(sid, *s) for s in satirlar])
    con.commit()
    con.close()
    return sid

def siparisleri_getir(kullanici_id):
    con = baglan()
    sipler = [dict(s) for s in con.execute(
        "SELECT * FROM siparisler WHERE kullanici_id=? ORDER BY id DESC", (kullanici_id,))]
    for s in sipler:
        s["kalemler"] = [dict(k) for k in con.execute("""
            SELECT k.*, u.ad AS urun_ad, u.emoji,
                   (SELECT karar FROM iadeler WHERE kalem_id = k.id ORDER BY id DESC LIMIT 1) AS iade_durumu
            FROM siparis_kalemleri k JOIN urunler u ON u.id = k.urun_id
            WHERE k.siparis_id = ?""", (s["id"],))]
    con.close()
    return sipler

# ---------- İade ----------
def kalemi_getir(kalem_id):
    con = baglan()
    k = con.execute("""
        SELECT k.*, s.kullanici_id, u.ad AS urun_ad, u.sinif_anahtari
        FROM siparis_kalemleri k
        JOIN siparisler s ON s.id = k.siparis_id
        JOIN urunler u ON u.id = k.urun_id
        WHERE k.id = ?""", (kalem_id,)).fetchone()
    con.close()
    return dict(k) if k else None

def iade_var_mi(kalem_id):
    con = baglan()
    var = con.execute("SELECT 1 FROM iadeler WHERE kalem_id=?", (kalem_id,)).fetchone()
    con.close()
    return var is not None

def iade_kaydet(kalem_id, foto_yolu, ai_tahmin, guven, karar, aciklama):
    con = baglan()
    con.execute("""INSERT INTO iadeler (kalem_id, foto_yolu, ai_tahmin, guven, karar, aciklama, tarih)
                   VALUES (?,?,?,?,?,?,?)""",
                (kalem_id, foto_yolu, ai_tahmin, guven, karar, aciklama, simdi()))
    con.commit()
    con.close()

def iadelerim_getir(kullanici_id):
    con = baglan()
    satirlar = con.execute("""
        SELECT i.*, u.ad AS urun_ad
        FROM iadeler i
        JOIN siparis_kalemleri k ON k.id = i.kalem_id
        JOIN siparisler s ON s.id = k.siparis_id
        JOIN urunler u ON u.id = k.urun_id
        WHERE s.kullanici_id = ? ORDER BY i.id DESC""", (kullanici_id,)).fetchall()
    con.close()
    return [dict(s) for s in satirlar]

def tum_iadeler():
    con = baglan()
    satirlar = con.execute("""
        SELECT i.*, u.ad AS urun_ad, kul.ad AS musteri
        FROM iadeler i
        JOIN siparis_kalemleri k ON k.id = i.kalem_id
        JOIN siparisler s ON s.id = k.siparis_id
        JOIN kullanicilar kul ON kul.id = s.kullanici_id
        JOIN urunler u ON u.id = k.urun_id
        ORDER BY i.id DESC""").fetchall()
    con.close()
    return [dict(s) for s in satirlar]

def iade_karari_guncelle(iade_id, karar):
    con = baglan()
    con.execute("UPDATE iadeler SET karar=?, aciklama=? WHERE id=?",
                (karar, "Yetkili tarafından incelendi.", iade_id))
    con.commit()
    con.close()

def tum_siparisler():
    con = baglan()
    sipler = [dict(s) for s in con.execute("""
        SELECT s.*, kul.ad AS musteri, kul.email AS musteri_email
        FROM siparisler s
        JOIN kullanicilar kul ON kul.id = s.kullanici_id
        ORDER BY s.id DESC""")]
    for s in sipler:
        s["kalemler"] = [dict(k) for k in con.execute("""
            SELECT k.*, u.ad AS urun_ad, u.emoji,
                   (SELECT karar FROM iadeler WHERE kalem_id = k.id ORDER BY id DESC LIMIT 1) AS iade_durumu
            FROM siparis_kalemleri k JOIN urunler u ON u.id = k.urun_id
            WHERE k.siparis_id = ?""", (s["id"],))]
    con.close()
    return sipler

def urun_ekle(ad, emoji, kategori, fiyat, sinif_anahtari=""):
    con = baglan()
    cur = con.execute(
        "INSERT INTO urunler (ad, emoji, kategori, fiyat, sinif_anahtari) VALUES (?,?,?,?,?)",
        (ad, emoji, kategori, fiyat, sinif_anahtari),
    )
    con.commit()
    row = con.execute("SELECT * FROM urunler WHERE id=?", (cur.lastrowid,)).fetchone()
    con.close()
    return dict(row)

def urun_guncelle(urun_id, fiyat=None, ad=None, emoji=None, kategori=None, sinif_anahtari=None):
    con = baglan()
    row = con.execute("SELECT * FROM urunler WHERE id=?", (urun_id,)).fetchone()
    if not row:
        con.close()
        return None
    con.execute(
        "UPDATE urunler SET ad=?, emoji=?, kategori=?, fiyat=?, sinif_anahtari=? WHERE id=?",
        (
            ad if ad is not None else row["ad"],
            emoji if emoji is not None else row["emoji"],
            kategori if kategori is not None else row["kategori"],
            fiyat if fiyat is not None else row["fiyat"],
            sinif_anahtari if sinif_anahtari is not None else row["sinif_anahtari"],
            urun_id,
        ),
    )
    con.commit()
    updated = con.execute("SELECT * FROM urunler WHERE id=?", (urun_id,)).fetchone()
    con.close()
    return dict(updated)
