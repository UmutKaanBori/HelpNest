"""Bilgi bankası değerlendirme verisi: eval/kb/docs.json ve eval/kb/questions.jsonl

3 belge: Manavınız politikası (depodaki PDF'in cümleleri) + 2 kurgusal mağaza (farklı üslup; gerçek bir şirketin metni değildir).
Her soru: cevabı içeren cümle kimlikleri veya `unanswerable` (belgede yok ama yakın konu). Elle yazılmıştır.

    python eval/kb/build_kb.py
"""
from __future__ import annotations

import hashlib
import json
from collections import Counter
from pathlib import Path

HERE = Path(__file__).resolve().parent

DOCS = {
    "manaviniz": ("Manavınız Müşteri Hizmetleri ve Satış Politikası", [
        ("m1", "iade", "Teslimden itibaren 48 saat (2 gün) içinde fotoğraflı kalite iade talebi oluşturulabilir."),
        ("m2", "iade", "Çürük, ezik, hasarlı veya yanlış teslim edilen her ürün türü ayrı seçilir ve her tür için o ürünü gösteren ayrı, net bir görsel ve açıklama eklenir."),
        ("m3", "iade", "Farklı ürünün fotoğrafı ilgili kalemin iadesi için kabul edilmez."),
        ("m4", "iade", "Belirsiz görseller ve uyuşmazlıklar müşteri temsilcisi tarafından incelenir."),
        ("m5", "degerlendirme", "Sipariş sahipliği, ödeme kaydı, başvuru süresi ve ürün-görsel eşleşmesi doğrulanır."),
        ("m6", "degerlendirme", "Koşulları sağlayan açık hasar talepleri otomatik onaylanabilir; diğerleri incelenir."),
        ("m7", "degerlendirme", "Demo mağazada ödeme müşteri bakiyesinden yapıldığından onaylı tutar aynı bakiyeye aktarılır."),
        ("m8", "degerlendirme", "Aynı kalem için mükerrer iade yapılmaz."),
        ("m9", "kargo", "Standart kargo ücreti 49,90 TL'dir."),
        ("m10", "kargo", "250 TL ve üzeri siparişlerde kargo ücretsizdir; bu tutarın altında standart kargo bedeli sipariş toplamına eklenir."),
        ("m11", "iptal", "Hazırlık aşamasındaki sipariş müşteri onayıyla iptal edilebilir; kalan ödeme bakiyeye aktarılır."),
        ("m12", "iptal", "Teslim edilmiş sipariş otomatik iptal edilemez."),
        ("m13", "iptal", "Teslimat adresi yalnızca hazırlık aşamasındaki sipariş için güncellenebilir."),
        ("m14", "yasal", "Bu 48 saatlik hızlı kalite bildirim süresi, ayıplı mala ilişkin kanuni başvuru ve seçimlik hakları sınırlandırmaz."),
        ("m15", "yasal", "Çabuk bozulan mallarda mesafeli satış cayma hakkı istisnaları ayrıca değerlendirilir."),
        ("m16", "yasal", "Çözülemeyen taleplerde müşteri onayıyla temsilciye aktarım yapılır."),
    ]),
    "yesilbakkal": ("Yeşil Bakkal Sıkça Sorulanlar (kurgusal)", [
        ("y1", "teslimat", "Siparişlerinizi hafta içi saat 18:00'e kadar verirseniz aynı gün kapınıza getiriyoruz."),
        ("y2", "teslimat", "Hafta sonu verilen siparişler pazartesi sabahı yola çıkar."),
        ("y3", "teslimat", "Teslimat ücretimiz sabit 35 TL'dir."),
        ("y4", "teslimat", "Sepetiniz 400 TL'yi geçtiğinde teslimat bizden."),
        ("y5", "odeme", "Kapıda nakit veya kartla ödeme yapabilirsiniz."),
        ("y6", "odeme", "Online ödemelerde tüm banka kartlarına 3 taksit imkânı sunuyoruz."),
        ("y7", "iade", "Beğenmediğiniz ürünü teslim aldığınız gün içinde kuryemize geri verebilirsiniz."),
        ("y8", "iade", "Ürün iadesinde ödemeniz 3 iş günü içinde kartınıza geri yüklenir."),
        ("y9", "iade", "Bozuk çıkan ürünleri fotoğrafla bildirirseniz bir sonraki siparişinizde yenisini ücretsiz göndeririz."),
        ("y10", "iptal", "Siparişinizi kurye yola çıkana kadar uygulamadan iptal edebilirsiniz."),
        ("y11", "iptal", "Kurye yola çıktıktan sonra iptal için müşteri hizmetlerimizi aramanız gerekir."),
        ("y12", "iletisim", "Müşteri hizmetlerimize her gün 09:00 ile 21:00 arasında ulaşabilirsiniz."),
        ("y13", "kampanya", "İlk siparişinize özel %10 indirim kodu e-posta adresinize gönderilir."),
        ("y14", "urun", "Ürünlerimizin tamamı yerel üreticilerden haftada iki kez tedarik edilir."),
        ("y15", "adres", "Teslimat adresinizi sipariş hazırlanmaya başlamadan önce değiştirebilirsiniz."),
        ("y16", "teslimat", "Şu an yalnızca İstanbul Anadolu yakasına teslimat yapıyoruz."),
        ("y17", "fatura", "Siparişlerinizle birlikte e-arşiv faturanız e-posta ile iletilir."),
        ("y18", "siparis", "Minimum sipariş tutarımız 150 TL'dir."),
    ]),
    "kuruyemis": ("Kuruyemiş Evi Mesafeli Satış Koşulları (kurgusal)", [
        ("k1", "teslimat", "Satıcı, siparişi onay tarihinden itibaren en geç 3 iş günü içinde kargoya teslim eder."),
        ("k2", "kargo", "Kargo bedeli 600 TL ve üzeri alışverişlerde Satıcı tarafından karşılanır."),
        ("k3", "kargo", "600 TL altındaki siparişlerde 59,90 TL kargo bedeli Alıcı tarafından ödenir."),
        ("k4", "kargo", "Gönderiler anlaşmalı kargo firması Yurtiçi Kargo ile yapılır."),
        ("k5", "cayma", "Alıcı, ambalajı açılmamış ürünlerde teslimden itibaren 14 gün içinde cayma hakkını kullanabilir."),
        ("k6", "cayma", "Ambalajı açılmış gıda ürünleri hijyen nedeniyle iade alınmaz."),
        ("k7", "iade", "Ayıplı veya hasarlı ulaşan ürünler için Alıcı, teslimden itibaren 7 gün içinde fotoğrafla başvuru yapar."),
        ("k8", "iade", "İade bedeli, ürünün depoya ulaşmasını takip eden 10 gün içinde ödeme yöntemine iade edilir."),
        ("k9", "odeme", "Ödemeler kredi kartı, banka kartı veya havale/EFT ile kabul edilir."),
        ("k10", "odeme", "Kapıda ödeme seçeneği bulunmamaktadır."),
        ("k11", "odeme", "Kredi kartı ile yapılan 1.000 TL üzeri alışverişlerde 6 aya kadar taksit uygulanır."),
        ("k12", "iptal", "Sipariş kargoya verilmeden önce Alıcının talebiyle iptal edilir ve ödeme tamamen iade edilir."),
        ("k13", "iptal", "Kargoya verilmiş siparişler iptal edilemez; Alıcı teslimattan sonra iade sürecini başlatabilir."),
        ("k14", "fatura", "Kurumsal alımlarda e-fatura düzenlenir; vergi numarasının sipariş notuna yazılması gerekir."),
        ("k15", "urun", "Ürünler serin ve kuru ortamda saklanmalıdır; son tüketim tarihi paket üzerinde yer alır."),
        ("k16", "teslimat", "Yurt dışına gönderim yapılmamaktadır."),
        ("k17", "hizmet", "Hediye paketi isteğe bağlı olarak 25 TL karşılığında hazırlanır."),
        ("k18", "kvkk", "Kişisel veriler 6698 sayılı KVKK kapsamında yalnızca sipariş süreci için işlenir."),
    ]),
}

U = None  # cevaplanamaz
Q = {
    "manaviniz": [
        ("iade süresi kaç gün", ["m1"]), ("kaç saat içinde iade talebi açabilirim", ["m1"]), ("ürün çürük geldi ne kadar sürede bildirmeliyim", ["m1"]),
        ("iade için son tarih ne zaman", ["m1"]), ("teslimattan sonra iade hakkım ne kadar", ["m1"]), ("iade suresi ne kadar", ["m1"]),
        ("iki gün geçti iade yapabilir miyim", ["m1", "m14"]), ("iade için fotoğraf gerekli mi", ["m1", "m2"]), ("resim yüklemem lazım mı iade için", ["m2", "m1"]),
        ("birden fazla ürün çürükse ne yapmalıyım", ["m2"]), ("her ürün için ayrı fotoğraf mı lazım", ["m2"]), ("ezik ürün iade olur mu", ["m2", "m1"]),
        ("yanlış ürün geldi iade edebilir miyim", ["m2"]), ("başka ürünün resmiyle iade olur mu", ["m3"]), ("domatesin fotoğrafını elma için yollasam olur mu", ["m3"]),
        ("fotoğraf net değilse ne olur", ["m4"]), ("görsel belirsizse kim karar veriyor", ["m4"]), ("anlaşmazlık olursa kim inceler", ["m4"]),
        ("iade talebimi nasıl değerlendiriyorsunuz", ["m5", "m6"]), ("iade onayında neler kontrol ediliyor", ["m5"]), ("iade otomatik onaylanır mı", ["m6"]),
        ("iademi kim onaylıyor", ["m6", "m4"]), ("iade param nereye yatıyor", ["m7"]), ("iade parası karta mı yatar", ["m7"]),
        ("onaylanan iade tutarı nereye geçer", ["m7"]), ("aynı ürünü iki kez iade edebilir miyim", ["m8"]), ("bir kalem için tekrar iade olur mu", ["m8"]),
        ("kargo ücreti ne kadar", ["m9"]), ("kargo kaç tl", ["m9"]), ("gönderim bedeli nedir", ["m9", "m10"]), ("kargo parası ne kadar", ["m9"]),
        ("ücretsiz kargo var mı", ["m10"]), ("kaç tl üzeri kargo bedava", ["m10"]), ("kargo ne zaman ücretsiz olur", ["m10"]), ("200 tl alışverişte kargo öder miyim", ["m10"]),
        ("bedava kargo limiti", ["m10"]), ("kargo ucretsiz mi", ["m10"]), ("siparişimi iptal edebilir miyim", ["m11"]), ("iptal edersem param ne olur", ["m11"]),
        ("hazırlanan siparişi iptal etmek mümkün mü", ["m11"]), ("iptal edince ödeme geri gelir mi", ["m11"]), ("teslim edilen sipariş iptal edilir mi", ["m12"]),
        ("siparişim geldi iptal edebilir miyim", ["m12"]), ("adresimi değiştirebilir miyim", ["m13"]), ("teslimat adresini güncellemek mümkün mü", ["m13"]),
        ("adres değişikliği ne zaman yapılabilir", ["m13"]), ("kanuni haklarım kısıtlanıyor mu", ["m14"]), ("ayıplı mal için yasal hakkım var mı", ["m14"]),
        ("48 saat kuralı yasal haklarımı etkiler mi", ["m14"]), ("cayma hakkı var mı", ["m15"]), ("meyve sebzede cayma hakkı nasıl", ["m15"]),
        ("sorunum çözülmezse ne olur", ["m16"]), ("temsilciye ne zaman aktarılırım", ["m16"]), ("insanla görüşebilir miyim sorun çözülmezse", ["m16"]),
        ("iade sürem doldu mu nasıl anlarım", ["m1"]), ("kago ücreti", ["m9"]), ("ücretsz kargo kaç tl", ["m10"]), ("iptl edersem para iadesi", ["m11"]),
        ("adres degisikligi", ["m13"]), ("fotograf olmadan iade", ["m2", "m1"]),
        ("taksit var mı", U), ("kapıda ödeme yapabilir miyim", U), ("hangi kargo firmasıyla çalışıyorsunuz", U), ("hafta sonu teslimat var mı", U),
        ("aynı gün teslimat yapıyor musunuz", U), ("fatura kesiyor musunuz", U), ("indirim kuponu var mı", U), ("yurt dışına gönderiyor musunuz", U),
        ("minimum sipariş tutarı ne", U), ("müşteri hizmetleri kaçta açılıyor", U), ("hediye paketi yapıyor musunuz", U), ("kredi kartıyla ödeme var mı", U),
        ("teslimat kaç günde olur", U), ("ürünler organik mi", U), ("kargo takip numarası nasıl alınır", U), ("üyelik iptali nasıl yapılır", U),
        ("toptan alımda indirim var mı", U), ("iade kargosu kimden", U), ("havale ile ödeme olur mu", U), ("mağazanız nerede", U), ("kampanyalarınız neler", U),
    ],
    "yesilbakkal": [
        ("bugün sipariş verirsem bugün gelir mi", ["y1"]), ("aynı gün teslimat var mı", ["y1"]), ("saat kaça kadar sipariş verirsem aynı gün gelir", ["y1"]),
        ("akşam altıdan sonra verirsem ne zaman gelir", ["y1"]), ("hafta sonu sipariş verirsem ne zaman gelir", ["y2"]), ("cumartesi sipariş versem", ["y2"]),
        ("pazar günü teslimat var mı", ["y2"]), ("teslimat ücreti ne kadar", ["y3"]), ("kargo kaç para", ["y3"]), ("getirme ücreti", ["y3"]),
        ("ücretsiz teslimat var mı", ["y4"]), ("kaç liralık alışverişte teslimat bedava", ["y4"]), ("400 tl üstü kargo ücretli mi", ["y4"]),
        ("kapıda ödeme var mı", ["y5"]), ("nakit ödeyebilir miyim", ["y5"]), ("kurye kart makinesi getiriyor mu", ["y5"]), ("taksit yapıyor musunuz", ["y6"]),
        ("kaç taksit var", ["y6"]), ("online ödemede taksit", ["y6"]), ("ürünü beğenmezsem iade edebilir miyim", ["y7"]), ("iade nasıl yapılıyor", ["y7", "y9"]),
        ("ne kadar sürede iade etmeliyim", ["y7"]), ("iade param ne zaman yatar", ["y8"]), ("iade ücreti karta kaç günde döner", ["y8"]),
        ("para iadesi ne zaman", ["y8"]), ("bozuk ürün gelirse ne olur", ["y9"]), ("çürük meyve geldi", ["y9"]), ("hasarlı ürün için ne yapmalıyım", ["y9"]),
        ("siparişimi iptal edebilir miyim", ["y10"]), ("iptal nasıl yapılır", ["y10", "y11"]), ("kurye yola çıktı iptal olur mu", ["y11"]),
        ("yoldaki siparişi nasıl iptal ederim", ["y11"]), ("müşteri hizmetleri saatleri", ["y12"]), ("kaçta arayabilirim", ["y12"]),
        ("destek hattı açık mı şimdi", ["y12"]), ("indirim var mı", ["y13"]), ("ilk siparişe kampanya", ["y13"]), ("indirim kodu nasıl alırım", ["y13"]),
        ("ürünler nereden geliyor", ["y14"]), ("ürünleriniz taze mi", ["y14"]), ("yerli üretici mi", ["y14"]), ("adresimi değiştirebilir miyim", ["y15"]),
        ("teslimat adresini sonradan değiştirmek", ["y15"]), ("hangi bölgelere teslimat var", ["y16"]), ("avrupa yakasına geliyor musunuz", ["y16"]),
        ("ankaraya gönderim var mı", ["y16"]), ("fatura veriyor musunuz", ["y17"]), ("e-fatura gelir mi", ["y17"]), ("minimum sipariş ne kadar", ["y18"]),
        ("en az kaç liralık sipariş verebilirim", ["y18"]), ("100 tl sipariş verebilir miyim", ["y18"]), ("teslimat ucreti", ["y3"]), ("kapida odeme", ["y5"]),
        ("taksitt var mi", ["y6"]), ("iade parasi", ["y8"]), ("musteri hizmetleri kacta", ["y12"]), ("bedava teslimat siniri", ["y4"]),
        ("akşam siparişi ertesi gün mü gelir", ["y1"]), ("iade için kuryeye mi vereceğim", ["y7"]), ("çalışma saatleriniz", ["y12"]),
        ("ürünler kaç günde bir geliyor", ["y14"]),
        ("hangi kargo firması getiriyor", U), ("kurumsal fatura kesiyor musunuz", U), ("hediye paketi var mı", U), ("yurt dışına gönderim", U),
        ("organik sertifikanız var mı", U), ("üyelik puanı var mı", U), ("abonelik sistemi var mı", U), ("toplu siparişte indirim", U),
        ("ürün değişimi yapıyor musunuz", U), ("kişisel verilerim nasıl işleniyor", U), ("havale ile ödeme olur mu", U), ("kripto para kabul ediyor musunuz", U),
        ("fiziksel mağazanız var mı", U), ("garanti veriyor musunuz", U), ("son kullanma tarihi geçmiş ürün", U), ("sipariş takip numarası", U),
        ("teslimat saatini seçebilir miyim", U), ("gece teslimat var mı", U), ("mağaza adresiniz neresi", U), ("sms ile bilgilendirme yapıyor musunuz", U),
    ],
    "kuruyemis": [
        ("siparişim ne zaman kargoya verilir", ["k1"]), ("kaç günde gönderiyorsunuz", ["k1"]), ("kargoya teslim süresi", ["k1"]), ("sipariş ne zaman yola çıkar", ["k1"]),
        ("ücretsiz kargo var mı", ["k2"]), ("kaç tl üzeri kargo bedava", ["k2"]), ("kargo ücretini kim ödüyor", ["k2", "k3"]), ("kargo ücreti ne kadar", ["k3"]),
        ("500 tl alışverişte kargo öder miyim", ["k3"]), ("kargo bedeli kaç tl", ["k3"]), ("hangi kargo ile gönderiyorsunuz", ["k4"]), ("kargo firması hangisi", ["k4"]),
        ("yurtiçi kargo mu", ["k4"]), ("cayma hakkım var mı", ["k5"]), ("kaç gün içinde iade edebilirim", ["k5", "k7"]), ("ürünü beğenmezsem iade", ["k5"]),
        ("açılmamış paketi iade edebilir miyim", ["k5"]), ("paketi açtım iade olur mu", ["k6"]), ("açılmış ürün iade alınır mı", ["k6"]), ("ambalajı açık fındık iade", ["k6"]),
        ("hasarlı ürün geldi ne yapmalıyım", ["k7"]), ("bozuk ürün için kaç gün içinde başvururum", ["k7"]), ("ezilmiş paket geldi", ["k7"]),
        ("iade param ne zaman yatar", ["k8"]), ("para iadesi kaç gün sürer", ["k8"]), ("iade ücreti nereye yatar", ["k8"]), ("hangi ödeme yöntemleri var", ["k9"]),
        ("havale ile ödeyebilir miyim", ["k9"]), ("banka kartı geçiyor mu", ["k9"]), ("kapıda ödeme var mı", ["k10"]), ("teslimatta nakit ödeyebilir miyim", ["k10"]),
        ("kapıda kartla ödeme", ["k10"]), ("taksit var mı", ["k11"]), ("kaç taksit yapıyorsunuz", ["k11"]), ("taksit için alt limit", ["k11"]),
        ("siparişimi iptal edebilir miyim", ["k12"]), ("iptal edersem param iade olur mu", ["k12"]), ("kargoya verilmeden iptal", ["k12"]),
        ("kargodaki siparişi iptal edebilir miyim", ["k13"]), ("kargoya verildi iptal olur mu", ["k13"]), ("kurumsal fatura kesiyor musunuz", ["k14"]),
        ("e-fatura alabilir miyim", ["k14"]), ("şirket adına fatura", ["k14"]), ("ürünleri nasıl saklamalıyım", ["k15"]), ("son kullanma tarihi nerede yazıyor", ["k15"]),
        ("yurt dışına gönderim var mı", ["k16"]), ("almanyaya kargo yapıyor musunuz", ["k16"]), ("hediye paketi var mı", ["k17"]), ("hediye paketi ücretli mi", ["k17"]),
        ("kişisel verilerim ne için kullanılıyor", ["k18"]), ("kvkk", ["k18"]), ("kargo ucreti kac", ["k3"]), ("kapida odeme", ["k10"]), ("taksitt", ["k11"]),
        ("iade sürsi", ["k5"]), ("hediy paketi", ["k17"]), ("kargo firmasi", ["k4"]),
        ("600 tl altı kargo ücretli mi", ["k3"]), ("iade bedeli karta mı döner", ["k8"]), ("eft ile ödeme", ["k9"]), ("en fazla kaç taksit", ["k11"]),
        ("aynı gün teslimat var mı", U), ("hafta sonu kargo çıkıyor mu", U), ("indirim kuponu var mı", U), ("ilk siparişe indirim", U),
        ("müşteri hizmetleri saatleri", U), ("mağazanız nerede", U), ("ürünler organik mi", U), ("toptan satış yapıyor musunuz", U),
        ("minimum sipariş tutarı var mı", U), ("kurye ile teslimat yapıyor musunuz", U), ("abonelik var mı", U), ("ürün değişimi yapıyor musunuz", U),
        ("puan sistemi var mı", U), ("kargo takip numarası nasıl alınır", U), ("glutensiz ürününüz var mı", U), ("kripto ile ödeme", U),
        ("telefonla sipariş verebilir miyim", U), ("teslimat adresimi değiştirebilir miyim", U), ("vegan ürün var mı", U), ("garanti süresi", U),
    ],
}


def main() -> None:
    docs = {d: {"title": t, "sentences": [{"id": i, "section": s, "text": x} for i, s, x in sents]} for d, (t, sents) in DOCS.items()}
    ids = {d: {s["id"] for s in v["sentences"]} for d, v in docs.items()}
    rows = []
    for d, qs in Q.items():
        seen = set()
        for j, (q, ans) in enumerate(sorted(qs, key=lambda p: hashlib.sha1(p[0].encode()).hexdigest())):
            assert q not in seen, q
            seen.add(q)
            if ans:
                assert set(ans) <= ids[d], (d, q, ans)
            rows.append({"id": f"{d}-{j:03d}", "doc": d, "question": q, "answers": ans or [], "answerable": bool(ans),
                         "split": "dev" if j % 2 == 0 else "test"})
    (HERE / "docs.json").write_text(json.dumps(docs, ensure_ascii=False, indent=1), encoding="utf-8")
    with (HERE / "questions.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for r in sorted(rows, key=lambda r: r["id"]):
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
    c = Counter((r["doc"], r["answerable"]) for r in rows)
    for d in DOCS:
        n_ans, n_un = c[(d, True)], c[(d, False)]
        print(f"{d}: {n_ans + n_un} soru, cevaplanamaz {n_un} (%{100 * n_un / (n_ans + n_un):.0f})")
    print("split:", Counter(r["split"] for r in rows))


if __name__ == "__main__":
    main()
