import requests
import pandas as pd
import streamlit as st

API = "http://127.0.0.1:8000"
st.set_page_config(page_title="Online Manav", page_icon="🍅", layout="wide")

# session_state: kullanıcı sayfada gezinirken bilgilerin hatırlandığı yer
if "kullanici" not in st.session_state:
    st.session_state.kullanici = None
if "sepet" not in st.session_state:
    st.session_state.sepet = {}   # {urun_id: adet}

# ================= GİRİŞ / KAYIT =================
if st.session_state.kullanici is None:
    st.title("🍅 Online Manav")
    sekme_giris, sekme_kayit = st.tabs(["Giriş yap", "Kayıt ol"])

    with sekme_giris:
        email = st.text_input("E-posta", key="g_email")
        sifre = st.text_input("Şifre", type="password", key="g_sifre")
        if st.button("Giriş yap"):
            r = requests.post(f"{API}/giris", json={"email": email, "sifre": sifre})
            if r.status_code == 200:
                st.session_state.kullanici = r.json()
                st.rerun()
            else:
                st.error(r.json()["detail"])

    with sekme_kayit:
        ad = st.text_input("Ad Soyad", key="k_ad")
        email2 = st.text_input("E-posta", key="k_email")
        sifre2 = st.text_input("Şifre (en az 6 karakter)", type="password", key="k_sifre")
        if st.button("Kayıt ol"):
            r = requests.post(f"{API}/kayit", json={"ad": ad, "email": email2, "sifre": sifre2})
            if r.status_code == 200:
                st.session_state.kullanici = r.json()
                st.rerun()
            else:
                st.error(r.json()["detail"])
    st.stop()   # giriş yapılmadıysa aşağıdaki hiçbir şey çalışmaz

# ================= GİRİŞ YAPILDI =================
kullanici = st.session_state.kullanici
menu = ["Mağaza", "Sepetim", "Siparişlerim", "İade Talebi"]
if kullanici["rol"] == "admin":
    menu.append("Yönetici Paneli")

st.sidebar.write(f"👤 **{kullanici['ad']}**")
sayfa = st.sidebar.radio("Menü", menu)
if st.sidebar.button("Çıkış yap"):
    st.session_state.kullanici = None
    st.session_state.sepet = {}
    st.rerun()

# ---------- MAĞAZA ----------
if sayfa == "Mağaza":
    st.title("🛒 Mağaza")
    urunler = requests.get(f"{API}/urunler").json()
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

# ---------- SEPET ----------
elif sayfa == "Sepetim":
    st.title("🧺 Sepetim")
    sepet = st.session_state.sepet
    if not sepet:
        st.info("Sepetiniz boş.")
    else:
        sozluk = {u["id"]: u for u in requests.get(f"{API}/urunler").json()}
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
        if st.button("Siparişi tamamla"):
            kalemler = [{"urun_id": uid, "adet": adet} for uid, adet in sepet.items()]
            r = requests.post(f"{API}/siparis",
                              json={"kullanici_id": kullanici["id"], "kalemler": kalemler})
            if r.status_code == 200:
                st.session_state.sepet = {}
                st.success(f"Siparişiniz alındı. Sipariş no: {r.json()['siparis_id']}")
            else:
                st.error("Sipariş oluşturulamadı.")

# ---------- SİPARİŞLERİM ----------
elif sayfa == "Siparişlerim":
    st.title("📦 Siparişlerim")
    siparisler = requests.get(f"{API}/siparisler/{kullanici['id']}").json()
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
    siparisler = requests.get(f"{API}/siparisler/{kullanici['id']}").json()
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
            if st.button("İade talebini gönder"):
                with st.spinner("Fotoğraf analiz ediliyor..."):
                    r = requests.post(f"{API}/iade",
                                      data={"kalem_id": secenekler[secim], "kullanici_id": kullanici["id"]},
                                      files={"foto": foto.getvalue()})
                if r.status_code != 200:
                    st.error(r.json()["detail"])
                else:
                    y = r.json()
                    guven = f" (Güven: %{y['guven']*100:.0f})" if y["guven"] > 0 else ""
                    mesaj = y["aciklama"] + guven
                    if y["karar"] == "ONAYLANDI":
                        st.success("✅ İade onaylandı. " + mesaj)
                    elif y["karar"] == "INCELEMEDE":
                        st.warning("🕐 İnceleniyor. " + mesaj)
                    else:
                        st.error("❌ İade reddedildi. " + mesaj)

    st.subheader("Geçmiş iade taleplerim")
    gecmis = requests.get(f"{API}/iadelerim/{kullanici['id']}").json()
    if gecmis:
        st.dataframe(pd.DataFrame(gecmis)[["tarih", "urun_ad", "karar", "aciklama"]],
                     use_container_width=True)
    else:
        st.caption("Henüz iade talebiniz yok.")

# ---------- YÖNETİCİ PANELİ ----------
elif sayfa == "Yönetici Paneli":
    st.title("📋 Yönetici Paneli")
    iadeler = requests.get(f"{API}/iadeler").json()
    if not iadeler:
        st.info("Henüz iade talebi yok.")
    else:
        df = pd.DataFrame(iadeler)
        st.dataframe(df[["id", "tarih", "musteri", "urun_ad", "ai_tahmin", "guven", "karar"]],
                     use_container_width=True)
        st.bar_chart(df["karar"].value_counts())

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
                    requests.post(f"{API}/iade/{i['id']}/karar", data={"karar": "ONAYLANDI"})
                    st.rerun()
                if b2.button("Reddet", key=f"red{i['id']}"):
                    requests.post(f"{API}/iade/{i['id']}/karar", data={"karar": "REDDEDILDI"})
                    st.rerun()