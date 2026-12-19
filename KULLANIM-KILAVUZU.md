# HelpNest kısa kullanım kılavuzu

HelpNest, WooCommerce mağazasına eklenen Türkçe destek asistanıdır. Müşterinin sorularını mağazanın kendi sayfalarından cevaplar, ürün önerir, fotoğraflı iadeyi yönetir. Mağaza sahibine iade, içgörü ve model ekranları sunar.

## Dil modeli (NestLM) olmadan çalışır mı?
**Evet.** Varsayılan ayar `HELPNEST_LLM_MODE=off`. Sohbet, arama, öneri ve iade küçük ML modelleriyle çalışır. Demo provası LLM kapalıyken 14/14 geçiyor. NestLM yalnızca isteğe bağlı bir ek katmandır: hızlı model emin olamazsa ona sorulur.

**NestLM ölçümü (19 Aralık, RTX 5070):**
- Kademeli mod (lr + NestLM) niyet doğruluğunu %91,2'den %93,1'e çıkarıyor.
- Ama 2 yanlış işlem yapıyor (iade talebini iptal sandı). Kalite kuralında yanlış işlem 0 olmalı, bu yüzden **kapalı kalıyor**.
- Tek başına NestLM %71,5'te kalıyor.

Ayrıntı: `ml/nestlm/RAPOR.md`. NestLM'i başlatmak için `pencere-2-yerel-model.bat` (ilk açılışta temel modeli indirir, ~2,3 GB).

## Başlatma (demo, bu bilgisayar)
1. Veritabanı ve WordPress:
   ```powershell
   . .\tools\wp-dev\ortak.ps1; Start-Db; Start-Web
   ```
2. HelpNest:
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo\helpnest-baslat.ps1
   ```
3. Kontrol: http://127.0.0.1:5095/health → `"durum":"hazir"`

Siteyi sıfırdan kurmak için `tools\wp-dev\demo-kur.ps1 -Sifirla` (yaklaşık 5 dk). Kapatmak için `helpnest-baslat.ps1 -Durdur`.

| Ne | Adres |
|---|---|
| Mağaza (müşteri) | http://127.0.0.1:8090 |
| WordPress yönetimi | http://127.0.0.1:8090/wp-admin/ |
| HelpNest paneli | http://127.0.0.1:5095 |

Şifreler: `.test-runs\wp-demo-hesaplar.txt` (git dışında). Müşteriler `musteri1` … `musteri5`, yönetici `admin`.

## Müşteri olarak
- Sağ alttaki **Destek** düğmesi sohbeti açar.
- **Soru:** "kargo hangi günler geliyor". Cevap, kaynak sayfa bağlantısıyla gelir.
- **Ürün:** "salata için ne alayım". Ürün kartları ve **Sepete ekle** düğmeleri çıkar; ekledikten sonra "yanına ne gider" önerisi gelir.
- **İade:** "domatesler ezik geldi". Fotoğraf yükleme formu açılır. Durum **Hesabım → İade taleplerim** altında görünür.
- Sipariş ve iade bilgisi için giriş gerekir. Ürün ve genel sorular girişsiz çalışır.

## Mağaza sahibi olarak (WordPress → HelpNest menüsü)
- **Kurulum:** tek tıkla bağlanma ve "Siteyi öğren".
- **İade talepleri:** fotoğraf, model önerisi ve gerekçesi, kötüye kullanım uyarısı, onay ya da ret. İade parasını sahip WooCommerce'te **kendisi** iade eder; HelpNest para hareketi yapmaz.
- **İçgörüler:** haftalık özet, soru eğilimleri, yorum analizi, talep tahmini, öneri satış katkısı.
- **Modeller:** her modelin ölçülen başarısı, taban yöntemle karşılaştırmalı.

## Eklenenler (17–19 Aralık)
- WordPress/WooCommerce eklentisi 1.0: kendi menüsü, tek tıkla bağlanma, imzalı kanal.
- Fotoğraflı iade (sohbetten ve Hesabım'dan), sahip onayıyla.
- İade kötüye kullanım uyarısı: aynı fotoğraf tekrarı (pHash) ve olağandışı iade oranı (ampirik Bayes).
- Siteyi öğrenen asistan: sayfalardan kaynaklı cevap, çelişki ve talimat saldırısı denetimi.
- Ürün arama (BM25 + e5), birlikte alınanlar önerisi, sohbetten sepete ekleme.
- İçgörüler ve talep tahmini.
- NestLM kademeli mod ve cevap doğallaştırma (varsayılan kapalı).
- Eğitilmiş NestLM LoRA adaptörü depoda; temel model Hugging Face'ten indiriliyor (UmutKaanBori).
- Gerçek ürün fotoğrafları, reklam bandı ve PDF katalog (eski demo mağaza, UmutKaanBori).
- Tek komutla demo site; Türkçe mağaza arayüzü, sade menü, ana sayfa mağaza.

## Çıkarılan / değişenler
- **Yüz ile giriş kaldırıldı:** biyometrik veri, KVKK riski. Yüz modelleri de silindi.
- Politika PDF'i yüklemek artık zorunlu ilk ekran değil; widget anahtarı PDF yüklenince açılıyor.
- Sohbette sipariş tamamlanınca sepet sıfırlanıyor.
- Temsilciye aktarımda tüm geçmiş yerine yalnızca özet ve aktarım sebebi gidiyor.
- Eski "Manavınız" demo mağazası (`frontend_web/`) silinmedi; WooCommerce dışı bağlayıcı örneği olarak duruyor.

## Bilinen sınırlar
- Verilerin çoğu **sentetik**; gerçek başarı pilot mağazada ölçülecek.
- Görsel iade modeli için bağımsız bir test seti yok.
- Yorumlarda duygu analizi zayıf (F1 0,62).
- "Hakkınızda bilgi verir misiniz" gibi bazı genel sorular temsilciye yönlendiriliyor.
- KVKK aydınlatma metni örnek; hukuki onaydan geçmedi.
