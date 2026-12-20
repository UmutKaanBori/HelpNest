=== HelpNest ===
Contributors: helpnest
Tags: woocommerce, customer support, chat, returns, turkish
Requires at least: 6.4
Tested up to: 7.2
Requires PHP: 7.4
WC requires at least: 8.0
WC tested up to: 11.3
Stable tag: 1.1.2
License: GPLv2 or later
License URI: https://www.gnu.org/licenses/gpl-2.0.html

WooCommerce mağazanız için Türkçe müşteri destek asistanı. Ürün ve sipariş soruları, iade talebi, temsilciye aktarım.

== Description ==

HelpNest, mağazanıza bir destek sohbeti ekler. Asistan ürün, fiyat ve stok bilgisini WooCommerce'ten okur. Kargo, iade ve ödeme sorularını yüklediğiniz politika belgesinden cevaplar. Emin olmadığı soruyu temsilciye aktarır. Oturum açmış müşteriye yalnızca kendi siparişi hakkında bilgi verir.

HelpNest hiçbir durumda para iadesi, sipariş iptali veya fiyat değişikliği yapmaz.

Eklenti incedir: asistan, arama ve modeller HelpNest sunucusunda çalışır. WordPress'te model çalıştırılmaz.

== External services ==

Bu eklenti, mağazanızın bağlandığı HelpNest sunucusuna (Kurulum ekranında girdiğiniz adres) veri gönderir. Bağlantı kurulmadan hiçbir veri gönderilmez.

* Bağlanırken: site adresi.
* Widget kullanıldığında: müşterinin sohbete yazdığı mesajlar.
* Oturum açmış müşteride: WooCommerce müşteri kimliği ve e-posta adresinin SHA-256 özeti (e-postanın kendisi değil), 10 dakika geçerli, imzalı bir anahtar içinde.
* Ürün ve sipariş bilgileri: bağlantıda üretilen WooCommerce REST anahtarıyla, müşterinin sorusu üzerine HelpNest tarafından okunur.
* Sipariş durumu değişiklikleri (WooCommerce webhook'u).
* Mağaza yöneticisinin yüklediği politika PDF'i ve yönetim ekranlarındaki işlemler.
* Sohbetten sepete ekleme: müşteri onayladığında ürün kimliği ve miktarı içeren imzalı bir belirteç sayfadaki HelpNest penceresinden eklentinin betiğine iletilir; ürün WooCommerce Store API'siyle sepete eklenir. Fiyat tarayıcıdan alınmaz.
* Siteyi öğren: yayımlanmış sayfa, yazı ve ürünlerin başlığı, adresi ve metni (ürünlerde fiyat ve stok gönderilmez). Sepet, ödeme, hesabım, şifreli, taslak, özel ve noindex sayfalar hiç gönderilmez. Kurulum ekranında hariç tuttuğunuz sayfaların içeriği gönderilmez.

HelpNest kullanım koşulları ve gizlilik politikası: barındırma kararı verildiğinde eklenecek (taslaklar docs/kvkk/ altında, avukat onayı bekliyor).

== Installation ==

1. Eklentiyi yükleyip etkinleştirin. WooCommerce etkin olmalı.
2. HelpNest → Kurulum ekranında HelpNest adresini girip "HelpNest'e bağlan" düğmesine basın.
3. HelpNest'te giriş yapıp bağlantıyı onaylayın. Anahtarlar, REST anahtarı ve sipariş webhook'u otomatik kurulur.
4. Politika PDF'inizi yükleyin ve "Widget'ı mağazada göster" seçeneğini açın.

== Changelog ==

= 1.1.2 =
* Mağazada eklenen ürünler sohbet sepetinde de görünür; sayfa uzun süre açık kalsa da müşteri girişi sohbette korunur.

= 1.1.1 =
* Sohbet sepeti mağaza sepetiyle eşitlenir: çıkarılan ürün, değişen miktar ve vazgeçilen sepet mağaza sepetine de yansır.

= 1.1.0 =
* Genel bakış: satış özeti (ciro, sipariş, ortalama sepet, günlük grafik, en çok satanlar) ve asistanın satışa katkısı.
* Kurulum: politika belgesi metni, belgeden öğrenilen kurallar ve onayı; ürün eşleştirme açıklamalı ve sayfalı.
* Gelen kutusu ve iade talepleri: sekmeler, tarihler, arama, sayfalama.
* İade onayında WooCommerce'te para hareketsiz iade kaydı; ret siparişe not olarak yazılır.
* Asistanı eğit: kendi soru-cevaplarınızı ekleme, düzenleme, silme.
* Modeller: NestLM aç/kapa anahtarı ve modellerin sade özeti.

= 1.0.0 =
* Kendi HelpNest menüsü: Genel bakış, Kurulum, Gelen kutusu, Asistanı eğit, Modeller.
* Tek tıkla bağlanma; imzalı sunucu-sunucu istekleri; REST anahtarı ve webhook otomatik.
* HelpNest Connector 0.2.0 ayarlarından geçiş.
