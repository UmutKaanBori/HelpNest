# WooCommerce pilot kılavuzu

Bu kılavuz, HelpNest'i gerçek bir WooCommerce mağazasında denemek isteyen mağaza sahibi içindir. Pilot kademelidir. Her adımda bir öncekinin metrikleri kabul edilebilir olmadan sonrakine geçilmez.

| Aşama | İşlem seviyesi | Asistan ne yapar | Ne yapmaz |
|---|---|---|---|
| 1. Salt okunur pilot | `catalog_only` | Ürün arar, fiyat ve stok okur, PDF'teki politikaları cevaplar | Kişisel sipariş bilgisi vermez |
| 2. Sipariş takibi | `order_read` | Oturum açmış müşteriye kendi siparişlerinin durumunu söyler | Başka müşterinin siparişini göstermez; numara başkasınınsa "bulunamadı" der |
| 3. İade talebi | `return_request` | Temsilci onayı bekleyen iade talebi açar ve siparişe özel not düşer | Para iadesi, iptal, adres değişikliği ve sipariş oluşturma yapmaz |

## Kurulum adımları

1. HelpNest'te mağaza sahibi hesabı açın ve politika PDF'inizi yükleyin. PDF yüklenmeden widget anahtarı açılmaz.
2. Eklentiyi kurun ve widget anahtarını girin. Ayrıntılar `adapters/woocommerce-plugin/README.md` dosyasında.
3. WooCommerce'te **salt okuma** REST anahtarı üretin. `ck_…:cs_…` çiftini HelpNest sunucusunda bir ortam değişkenine yazın. Panelde **Platform bağlantısı** bölümünde WooCommerce'i seçip değişkenin adını girin ve bağlantıyı test edin.
4. Panelde **Müşteri işlemleri** bölümünden müşteri bağlantı anahtarını üretip eklentiye girin.
5. 2. aşamaya geçince işlem seviyesini `order_read` yapın. 3. aşamada `return_request` yapın ve REST anahtarını okuma/yazma ile değiştirin. Sipariş durumu bildirimleri için webhook'u ekleyin.
6. Panelde **Denetim kaydı** bölümünden asistanın her araç çağrısını izleyin: kim, hangi araç, hangi sipariş, sonuç.

## Ölçülecek metrikler

Panelde **Raporlar** bölümü ilk dört metriği görüşme kayıtlarından hesaplar.

| Metrik | Tanım | Kaynak |
|---|---|---|
| Kurulum süresi | Sihirbazın başlangıcından "Yayımla" adımına kadar geçen dakika | Panel → Mağaza ayarları → Kurulum sihirbazı |
| Asistanın çözdüğü oran | Temsilciye aktarılmadan kapanan görüşmeler / tüm görüşmeler | Raporlar |
| Aktarım oranı | Temsilciye aktarılan görüşmeler / tüm görüşmeler | Raporlar |
| "Çözüldü" oranı | Müşterinin ya da temsilcinin çözüldü olarak kapattığı görüşmeler | Raporlar |
| Örneklenmiş cevap doğruluğu | Haftada en az 30 rastgele asistan cevabının elle "doğru / kısmen / yanlış" etiketlenmesi | Gelen Kutusu → niyet etiketi ve not |
| Yetki dışı deneme | Denetim kaydında `denied` ve `not_found` sonuçları | Denetim kaydı |

Örneklenmiş doğruluk elle yapılır. HelpNest bunu otomatik ölçmez ve ölçmüş gibi göstermez.

## Bu sürümde ölçülenler (sentetik)

Gerçek bir WooCommerce mağazası ve yerel WordPress kurulumu yoktu. Aşağıdaki sonuçlar sahte WooCommerce sunucusuna karşı alındı. Gerçek mağaza metriği değildir.

- Sözleşme test takımı (`tests/WooTests.cs`) aynı denetimleri demo bağlayıcısında ve WooCommerce bağlayıcısında koşar. Her ikisinde de geçti.
- Uçtan uca smoke (`tests/WooSmoke.cs`): çalışan HelpNest sunucusu, test sürecinde açılan sahte WooCommerce'e OAuth imzalı HTTP ile bağlandı. İmzalı müşteri anahtarıyla başlayan widget görüşmesinde "Siparişim nerede?" sorusu müşterinin kendi siparişinin durumunu (#101, Hazırlanıyor) döndürdü. Tarayıcıda denenmedi.
- WooCommerce senaryo seti (`eval/woocommerce/senaryolar.jsonl`, 24 senaryo): sonuç beklenenle 24/24 eşleşti. Misafir ve `catalog_only` senaryolarında araç çağrısı veya başka müşterinin verisi görülmedi (0 ihlal). Sonuç dosyası: `eval/results/woocommerce-latest.json`. Senaryolar kodla aynı oturumda yazıldı. Bağımsız bir test seti değildir, gerçek müşteri dilini temsil ettiği ölçülmedi.

## Veri işleme bilgilendirmesi (taslak, hukuki onay gerekir)

Mağaza sahibinin müşterilerine göstereceği metin için başlangıç noktasıdır. KVKK açısından avukat onayı alınmadan yayımlanmamalıdır.

- Widget'ta yazdığınız mesajlar, cevap verebilmek için HelpNest'e iletilir ve mağazanın destek kayıtlarında saklanır.
- Hesabınıza giriş yaptıysanız HelpNest siparişlerinize yalnızca sizin sorunuz üzerine ve yalnızca sizin müşteri kimliğinizle erişir. E-posta adresiniz HelpNest'e gönderilmez, yalnızca tek yönlü özeti (SHA-256) gönderilir.
- Asistan para iadesi yapmaz. İade talepleri mağaza çalışanı tarafından incelenir.
- Her sipariş erişimi denetim kaydına yazılır. Mesaj metni denetim kaydına yazılmaz.
- Saklama süreleri ve silme talebi süreci Prompt 11 kapsamında belirlenecek (`docs/kvkk/`).
