# Taze Manav

Online manav uygulaması. Müşteri hasarlı ürün fotoğrafı yükler, YOLOv8 modeli ürünün çürük olup olmadığına karar verir.

## Kurulum
```
python -m venv .venv
.venv\Scripts\activate
pip install -r requirements.txt
```

## Çalıştırma

### Modern Web Arayüzü + API (Önerilen — Tek Komut)
```
uvicorn backend.main:app --port 8000
```
Tarayıcıda `http://localhost:8000` adresini açın (WebAuthn / Yüz Doğrulama için `localhost` kullanın).

### Opsiyonel Streamlit Arayüzü
```
streamlit run frontend/app.py
```

Yönetici girişi: admin@manav.com / admin123 (veya kayıt sonrası tek tıkla Passkey / Yüz Doğrulama)