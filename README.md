# HelpNest

Beklenen işlev : Müşteri hasarlı ürün fotoğrafı yükler, YOLOv8 modeli ürünün çürük olup olmadığına karar verir. İşletme yönetim politikalarınca müşteriyle otonom iletişim sağlanır.

## Kurulum
```
python -m venv .venv
.venv\Scripts\activate
pip install -r requirements.txt
```

## Çalıştırma (iki ayrı terminalde)
```
uvicorn backend.main:app --reload
```
```
streamlit run frontend/app.py
```

Yönetici girişi: admin@manav.com / admin123
