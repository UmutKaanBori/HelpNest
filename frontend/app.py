import json
import uuid
from urllib.parse import quote

import pandas as pd
import requests as http
import streamlit as st

API = "http://localhost:8000"
st.set_page_config(page_title="Taze Manav", page_icon="🍅", layout="wide")

st.markdown(
    """
    <style>
      .block-container { padding-top: 1.5rem; max-width: 1200px; }
      div[data-testid="stMetric"] {
        background: rgba(16, 185, 129, 0.08);
        border: 1px solid rgba(16, 185, 129, 0.22);
        padding: 12px 16px;
        border-radius: 14px;
      }
      .stButton > button { border-radius: 10px; font-weight: 600; }
    </style>
    """,
    unsafe_allow_html=True,
)


def api_headers(extra: dict | None = None) -> dict:
    headers = dict(extra or {})
    user = st.session_state.get("kullanici")
    if user and user.get("token"):
        headers["Authorization"] = f"Bearer {user['token']}"
    return headers


def api_get(path: str):
    return http.get(f"{API}{path}", headers=api_headers(), timeout=20)


def api_post(path: str, **kwargs):
    headers = api_headers(kwargs.pop("headers", None))
    return http.post(f"{API}{path}", headers=headers, timeout=30, **kwargs)


if "kullanici" not in st.session_state:
    st.session_state.kullanici = None
if "sepet" not in st.session_state:
    st.session_state.sepet = {}

# ================= GİRİŞ / KAYIT =================
if st.session_state.kullanici is None:
    st.title("🍅 Taze Manav")
    st.caption("Modern web arayüzü ve yüz doğrulamalı (WebAuthn/Passkey) giriş için doğrudan web uygulamasını da kullanabilirsiniz.")
    st.link_button("🛡️ Yüz Doğrulama / Passkey ile Web Uygulamasını Aç (localhost:8000)", API)

    sekme_giris, sekme_kayit, sekme_sahip = st.tabs(["Müşteri Girişi", "Kayıt Ol", "Site Sahibi Girişi"])

    with sekme_giris:
        email = st.text_input("Kullanıcı adı veya mevcut e-posta", key="g_email")
        sifre = st.text_input("Şifre", type="password", key="g_sifre")
        if st.button("Giriş yap", type="primary"):
            r = http.post(f"{API}/giris", json={"email": email, "sifre": sifre}, timeout=15)
            if r.status_code == 200:
                st.session_state.kullanici = r.json()
                st.rerun()
            else:
                st.error(r.json().get("detail", "Giriş başarısız."))

    with sekme_kayit:
        ad = st.text_input("Ad Soyad", key="k_ad")
        email2 = st.text_input("Kullanıcı adı", key="k_email")
        sifre2 = st.text_input("Şifre (en az 6 karakter)", type="password", key="k_sifre")
        if st.button("Kayıt ol", type="primary"):
            r = http.post(f"{API}/kayit", json={"ad": ad, "username": email2, "sifre": sifre2}, timeout=15)
            if r.status_code == 200:
                st.session_state.kullanici = r.json()
                st.rerun()
            else:
                st.error(r.json().get("detail", "Kayıt başarısız."))

    with sekme_sahip:
        st.info("Site sahibi girişi sonrası doğrudan Yönetim Paneline erişebilirsiniz.")
        admin_email = st.text_input("Yönetici e-posta", value="admin@manav.com", key="a_email")
        admin_sifre = st.text_input("Şifre", type="password", key="a_sifre")
        if st.button("Yönetim Paneline Giriş", type="primary"):
            r = http.post(f"{API}/giris", json={"email": admin_email, "sifre": admin_sifre}, timeout=15)
            if r.status_code == 200:
                st.session_state.kullanici = r.json()
                st.session_state.default_page = "Yönetici Paneli"
                st.rerun()
            else:
                st.error(r.json().get("detail", "Giriş başarısız."))
    st.stop()

# ================= GİRİŞ YAPILDI =================
kullanici = st.session_state.kullanici
menu = ["Mağaza", "Sepetim", "Siparişlerim", "İade Talebi", "Destek"]
if kullanici["rol"] == "admin":
    menu.append("Yönetici Paneli")

wallet = api_get("/cuzdan")
if wallet.ok:
    st.sidebar.metric("Demo Cüzdan", f"{wallet.json()['kurus'] / 100:.2f} TL")

st.sidebar.write(f"👤 **{kullanici['ad']}**")
default_idx = menu.index(st.session_state.pop("default_page", "Mağaza")) if st.session_state.get("default_page") in menu else 0
sayfa = st.sidebar.radio("Menü", menu, index=default_idx)
st.sidebar.link_button("🌐 Modern Web Arayüzü", API)

if st.sidebar.button("Çıkış yap"):
    api_post("/cikis")
    st.session_state.pop("checkout", None)
    st.session_state.pop("verification", None)
    st.session_state.kullanici = None
    st.session_state.sepet = {}
    st.rerun()

# ---------- MAĞAZA ----------
if sayfa == "Mağaza":
    st.title("🛒 Mağaza")
    urunler = api_get("/urunler").json()
    kategoriler = ["Hepsi"] + sorted({u["kategori"] for u in urunler})
    kat = st.selectbox("Kategori", kategoriler)
    liste = [u for u in urunler if kat == "Hepsi" or u["kategori"] == kat]

    sutunlar = st.columns(3)
    for i, u in enumerate(liste):
        with sutunlar[i % 3].container(border=True):
            st.markdown(f"### {u['emoji']} {u['ad']}")
            st.write(f"{u['fiyat']:.2f} TL / kg")
            adet = st.number_input("Adet", 1, 10, 1, key=f"adet{u['id']}")
            if st.button("Sepete ekle", key=f"ekle{u['id']}"):
                st.session_state.sepet[u["id"]] = st.session_state.sepet.get(u["id"], 0) + adet
                st.toast(f"{u['ad']} sepete eklendi")

# ---------- DESTEK ----------
elif sayfa == "Destek":
    st.title("💬 Canlı Destek")
    st.link_button("Destek görüşmesini aç", API + "/destek")

# ---------- SEPET ----------
elif sayfa == "Sepetim":
    st.title("🧺 Sepetim")
    sepet = st.session_state.sepet
    if not sepet:
        st.info("Sepetiniz boş.")
    else:
        sozluk = {u["id"]: u for u in api_get("/urunler").json()}
        toplam = 0
        for uid, adet in list(sepet.items()):
            u = sozluk[uid]
            tutar = u["fiyat"] * adet
            toplam += tutar
            c1, c2, c3 = st.columns([4, 2, 1])
            c1.write(f"{u['emoji']} **{u['ad']}** x {adet}")
            c2.write(f"{tutar:.2f} TL")
            if c3.button("Sil", key=f"sil{uid}"):
                del sepet[uid]
                st.rerun()
        st.subheader(f"Toplam: {toplam:.2f} TL")
        if st.button("Siparişi tamamla", type="primary"):
            kalemler = [{"urun_id": uid, "adet": adet} for uid, adet in sepet.items()]
            signature = tuple(sorted(sepet.items()))
            if st.session_state.get("checkout", (None,))[0] != signature:
                st.session_state.checkout = (signature, uuid.uuid4().hex)
            r = api_post(
                "/siparis",
                headers={"Idempotency-Key": st.session_state.checkout[1]},
                json={"kullanici_id": kullanici["id"], "kalemler": kalemler},
            )
            if r.status_code == 200:
                st.session_state.sepet = {}
                del st.session_state.checkout
                st.success(f"Siparişiniz alındı. Sipariş no: {r.json()['siparis_id']}")
            else:
                st.error(r.json().get("detail", "Sipariş oluşturulamadı."))

# ---------- SİPARİŞLERİM ----------
elif sayfa == "Siparişlerim":
    st.title("📦 Siparişlerim")
    siparisler = api_get(f"/siparisler/{kullanici['id']}").json()
    if not siparisler:
        st.info("Henüz siparişiniz yok.")
    for s in siparisler:
        with st.expander(f"Sipariş #{s['id']} - {s['tarih']} - {s['toplam']:.2f} TL"):
            for k in s["kalemler"]:
                durum = f"  →  iade: **{k['iade_durumu']}**" if k["iade_durumu"] else ""
                st.write(f"{k['emoji']} {k['urun_ad']} x {k['adet']}{durum}")

# ---------- İADE TALEBİ ----------
elif sayfa == "İade Talebi":
    st.title("↩️ İade Talebi")
    siparisler = api_get(f"/siparisler/{kullanici['id']}").json()
    secenekler = {}
    for s in siparisler:
        for k in s["kalemler"]:
            if not k["iade_durumu"]:
                secenekler[f"Sipariş #{s['id']} - {k['emoji']} {k['urun_ad']} x {k['adet']}"] = k["id"]

    if not secenekler:
        st.info("İade talebi açabileceğiniz ürün yok.")
    else:
        secim = st.selectbox("İade etmek istediğiniz ürün", list(secenekler))
        foto = st.file_uploader("Ürünün fotoğrafı", type=["jpg", "jpeg", "png"])
        if foto:
            st.image(foto, width=300)
            if st.button("İade talebini gönder", type="primary"):
                with st.spinner("Fotoğraf analiz ediliyor..."):
                    r = api_post(
                        "/iade",
                        data={"kalem_id": secenekler[secim], "kullanici_id": kullanici["id"]},
                        files={"foto": foto.getvalue()},
                    )
                if r.status_code != 200:
                    st.error(r.json().get("detail", "İade talebi gönderilemedi."))
                else:
                    y = r.json()
                    st.write("Model tahmini:", y["tahmin"])
                    guven = f" (Güven: %{y['guven'] * 100:.0f})" if y["guven"] > 0 else ""
                    mesaj = y["aciklama"] + guven
                    if y["karar"] == "ONAYLANDI":
                        st.success("✅ İade onaylandı. " + mesaj)
                    elif y["karar"] == "INCELEMEDE":
                        st.warning("🕐 İnceleniyor. " + mesaj)
                    else:
                        st.error("❌ İade reddedildi. " + mesaj)

    st.subheader("Geçmiş iade taleplerim")
    gecmis = api_get(f"/iadelerim/{kullanici['id']}").json()
    if gecmis:
        st.dataframe(pd.DataFrame(gecmis)[["tarih", "urun_ad", "karar", "aciklama"]], use_container_width=True)
    else:
        st.caption("Henüz iade talebiniz yok.")

# ---------- YÖNETİCİ PANELİ ----------
elif sayfa == "Yönetici Paneli":
    st.title("📋 Site Sahibi Yönetim Paneli")

    with st.expander("🛡️ Yüz Doğrulamalı Passkey Tanımla (Opsiyonel / Önerilen)"):
        st.caption("Tek tıkla cihaz yüz doğrulaması eklemek için modern web arayüzünü kullanabilirsiniz.")
        if st.button("Passkey kurulumu başlat"):
            challenge = api_post("/anahtar/baslat")
            challenge.raise_for_status()
            st.session_state.verification = quote(json.dumps(challenge.json()), safe="")
        if st.session_state.get("verification"):
            st.link_button("Cihazla doğrula", f"{API}/passkey#" + st.session_state.verification)

    response = api_get("/iadeler")
    response.raise_for_status()
    iadeler = response.json()
    support = api_get("/yonetim/destek").json()
    stats = support["ozet"]

    st.subheader("Destek analitiği")
    c_a, c_b, c_c, c_d = st.columns(4)
    c_a.metric("Görüşme", stats["gorusme"])
    c_b.metric("Temsilciye aktarılan", stats["aktarilan"])
    c_c.metric("AI memnuniyeti", f"{stats['ortalama']:.1f}" if stats["ortalama"] else "-")
    c_d.metric("Oy sayısı", stats["oy"])

    with st.expander("Şirket politikası ekle veya güncelle"):
        title = st.text_input("Politika başlığı")
        terms = st.text_input("Arama kelimeleri")
        policy_text = st.text_area("Onaylı politika metni")
        if st.button("Politikayı kaydet") and all(s.strip() for s in (title, terms, policy_text)):
            api_post("/yonetim/politika", json={"title": title, "terms": terms, "text": policy_text}).raise_for_status()
            st.success("Politika kaydedildi.")

    for conversation in support["kuyruk"]:
        ticket = conversation["id"]
        with st.expander("Destek görüşmesi " + ticket[:6]):
            st.dataframe(conversation["gecmis"])
            if st.button("Görüşmeyi kapat", key="close" + ticket):
                api_post("/yonetim/kapat", json={"ticket": ticket}).raise_for_status()
                st.rerun()
            answer = st.text_input("Temsilci yanıtı", key="msg" + ticket)
            if st.button("Yanıtla", key="send" + ticket) and answer.strip():
                api_post("/yonetim/yanit", json={"ticket": ticket, "message": answer}).raise_for_status()
                st.rerun()

    if not iadeler:
        st.info("Henüz iade talebi yok.")
    else:
        df = pd.DataFrame(iadeler)
        st.dataframe(df[["id", "tarih", "musteri", "urun_ad", "ai_tahmin", "guven", "karar"]], use_container_width=True)
        st.subheader("İnceleme bekleyenler")
        bekleyen = [i for i in iadeler if i["karar"] == "INCELEMEDE"]
        if not bekleyen:
            st.caption("İnceleme bekleyen talep yok.")
        for i in bekleyen:
            with st.container(border=True):
                c1, c2 = st.columns([1, 2])
                c1.image(i["foto_yolu"], width=250)
                c2.write(f"**{i['musteri']}** - {i['urun_ad']} ({i['tarih']})")
                c2.write(f"AI: {i['ai_tahmin']} - {i['aciklama']}")
                b1, b2 = c2.columns(2)
                if b1.button("Onayla", key=f"on{i['id']}"):
                    api_post(f"/iade/{i['id']}/karar", data={"karar": "ONAYLANDI"}).raise_for_status()
                    st.rerun()
                if b2.button("Reddet", key=f"red{i['id']}"):
                    api_post(f"/iade/{i['id']}/karar", data={"karar": "REDDEDILDI"}).raise_for_status()
                    st.rerun()
