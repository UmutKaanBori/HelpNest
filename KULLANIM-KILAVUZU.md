# HelpNest kısa kullanım kılavuzu

HelpNest, WooCommerce mağazasına eklenen Türkçe destek asistanıdır. Müşterinin sorularını mağazanın kendi sayfalarından cevaplar, ürün önerir, fotoğraflı iadeyi yönetir. Mağaza sahibine iade, içgörü ve model ekranları sunar.

## Dil modeli (NestLM) olmadan çalışır mı?
**Evet.** Sohbet, arama, öneri ve iade küçük ML modelleriyle çalışır; NestLM kapalıysa HelpNest dil modelsiz cevap verir. Demo başlatıcısı NestLM'i açar (`cascade`): kurallar ve niyet modeli bir işlem bulamazsa NestLM dolaylı mesajı ("şehri yanlış girmişim", "yenmeyecek halde geldi") anlayıp adres/iade/sipariş adımını **yedek olarak** önerir; işlem yine müşteri onayıyla başlar. Kargo, iade, kupon gibi hazır cevaplar NestLM beklenmeden anında gelir (giriş cümlesi `HELPNEST_POLICY_REPHRASE=1` ile açılabilir). `baslat.bat` bu başlatıcıyı kullanır.

**NestLM ölçümü (19 Aralık, RTX 5070):** kademeli mod (lr + NestLM) niyet doğruluğunu %91,2'den %93,1'e çıkarıyor; tek başına NestLM %71,5'te kalıyor. Bu yüzden ilk karar her zaman hızlı niyet modelindedir.

Ayrıntı: `ml/nestlm/RAPOR.md`. NestLM'i başlatmak için `pencere-2-yerel-model.bat` (ilk açılışta temel modeli indirir, ~2,5 GB).

## Başlatma ve giriş
Kurulum, adresler ve şifreler [README](README.md) dosyasındadır. Kurulumdan sonra `baslat.bat` açar, `durdur.bat` kapatır.

## Mağaza sahibi HelpNest'i nasıl bağlar (adım adım)
`KUR-HEPSI.bat` bu adımları örnek mağaza için zaten yapar. Gerçek bir mağazada yapmak için:
1. **Eklentiyi kur:** WordPress yönetimi → Eklentiler → Yeni ekle → Yükle ile HelpNest zip'ini (`tools\wp-dev\paketle.py`) yükleyip etkinleştir. Solda **HelpNest** menüsü çıkar.
2. **Bağlan:** HelpNest → Kurulum ekranında HelpNest adresini (`http://127.0.0.1:5095`) ve işlem seviyesini (iade için `return_request`) seç, **HelpNest'e bağlan**'a bas.
3. **Onayla:** Açılan HelpNest sayfasında mağaza sahibi hesabıyla giriş yap (yoksa kayıt ol) ve izin ekranında **Onayla**. Anahtarlar, REST erişimi ve sipariş webhook'u otomatik kurulur; elle anahtar kopyalanmaz.
4. **Politika PDF'i:** Kurulum ekranında kargo/iade politikasını PDF olarak yükle. Asistan bu kurallara göre cevap verir; widget anahtarı bundan sonra açılır.
5. **Widget'ı aç:** Karşılama mesajını yaz, **Widget'ı mağazada göster**'i işaretleyip kaydet. Mağazanın sağ altında **Destek** düğmesi çıkar.
6. **Ürün eşleştirme:** Ürünlerin hangi görsel model sınıfına (domates, elma…) karşılık geldiğini onayla; fotoğraflı iade bunu kullanır.
7. **Siteyi öğren:** **Siteyi öğren**'e bas. Asistan kargo, iade, SSS gibi sayfaları okuyup cevaplarında kaynak gösterir.
8. **Günlük kullanım:** HelpNest → İade talepleri ekranında fotoğraf ve model önerisine bakıp onayla ya da reddet. Onaylanan iadede parayı WooCommerce → Siparişler → İade ile sen iade edersin; demo bakiye ile ödenmiş siparişte tutar müşterinin bakiyesine döner. **Otomatik onay:** model fotoğrafta doğru ürünü ve bozulmayı görürse çürük/ezik talebi beklemeden onaylanır; demo mağazada tutar bakiyeye kendiliğinden döner. `HELPNEST_RETURN_AUTO_APPROVE=off` ile kapatılır.

## Müşteri olarak
- Sağ alttaki **Destek** düğmesi sohbeti açar.
- **Soru:** "kargo hangi günler geliyor". Cevap, kaynak sayfa bağlantısıyla gelir.
- **Sipariş:** "2 kilo muz ve 2 kilo elma istiyorum". Fiyatlı sepet ve "başka eklemek istediğiniz var mı" gelir; "yok" yazınca kayıtlı teslimat adresi gösterilip onay istenir, "evet" ile sipariş demo bakiyeden ödenerek oluşur.
- **Ürün:** "salata için ne alayım". Ürün kartları ve **Sepete ekle** düğmeleri çıkar; ekledikten sonra "yanına ne gider" önerisi gelir.
- **İade:** "domatesler ezik geldi". Fotoğraf yükleme formu açılır. Durum **Hesabım → İade taleplerim** altında görünür.
- Sipariş ve iade bilgisi için giriş gerekir. Ürün ve genel sorular girişsiz çalışır.

## Mağaza sahibi olarak (WordPress → HelpNest menüsü)
- **Kurulum:** tek tıkla bağlanma ve "Siteyi öğren".
- **İade talepleri:** fotoğraf, model önerisi ve gerekçesi, kötüye kullanım uyarısı, onay ya da ret. İade parasını sahip WooCommerce'te **kendisi** iade eder; HelpNest para hareketi yapmaz. **Otomatik onay:** model fotoğrafta doğru ürünü ve bozulmayı görürse çürük/ezik talebi beklemeden onaylanır; demo mağazada tutar bakiyeye kendiliğinden döner. `HELPNEST_RETURN_AUTO_APPROVE=off` ile kapatılır.
- **İçgörüler:** haftalık özet, soru eğilimleri, yorum analizi, talep tahmini, öneri satış katkısı.
- **Modeller:** her modelin ölçülen başarısı, taban yöntemle karşılaştırmalı.

## Bilinen sınırlar
- Verilerin çoğu **sentetik**; gerçek başarı pilot mağazada ölçülecek.
- Görsel iade modeli için bağımsız bir test seti yok.
- Yorumlarda duygu analizi zayıf (F1 0,62).
- "Hakkınızda bilgi verir misiniz" gibi bazı genel sorular temsilciye yönlendiriliyor.
- KVKK aydınlatma metni örnek; hukuki onaydan geçmedi.
