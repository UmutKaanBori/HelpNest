<?php
/**
 * Plugin Name: HelpNest demo – mağaza Türkçesi
 * Description: Demo manav sitesinde müşterinin gördüğü WooCommerce metinlerini Türkçeye çevirir. Sunum internetsiz yapıldığı için
 *              resmî dil paketi indirilmez; yalnızca mağaza, sepet, ödeme ve hesap ekranlarındaki metinler burada sabitlenir.
 *              tools/wp-dev/wp-kur.php demo-gorunum adımı bu dosyayı wp-content/mu-plugins klasörüne kopyalar. Yalnızca demo içindir.
 *
 * @package HelpNest
 */

defined( 'ABSPATH' ) || exit;

/** İngilizce metin → Türkçe karşılığı (WooCommerce metin alanı). */
function helpnest_demo_tr_map() {
	static $map = null;
	if ( null !== $map ) {
		return $map;
	}
	$map = array(
		// Mağaza listesi ve ürün kartı.
		'Add to cart'                                    => 'Sepete ekle',
		'Read more'                                      => 'İncele',
		'Select options'                                 => 'Seçenekler',
		'Out of stock'                                   => 'Stokta yok',
		'In stock'                                       => 'Stokta var',
		'%s in stock'                                    => '%s adet stokta',
		'Sale!'                                          => 'İndirim!',
		'Shop'                                           => 'Mağaza',
		'Home'                                           => 'Ana sayfa',
		'Default sorting'                                => 'Varsayılan sıralama',
		'Sort by popularity'                             => 'En çok satanlar',
		'Sort by average rating'                         => 'En yüksek puan',
		'Sort by latest'                                 => 'En yeniler',
		'Sort by price: low to high'                     => 'Fiyat: düşükten yükseğe',
		'Sort by price: high to low'                     => 'Fiyat: yüksekten düşüğe',
		'Showing the single result'                      => 'Tek ürün gösteriliyor',
		'Showing all %1$d result'                        => '%1$d ürünün tümü gösteriliyor',
		'Showing all %1$d results'                       => '%1$d ürünün tümü gösteriliyor',
		'Showing %1$d&ndash;%2$d of %3$d result'         => '%3$d üründen %1$d&ndash;%2$d gösteriliyor',
		'Showing %1$d&ndash;%2$d of %3$d results'        => '%3$d üründen %1$d&ndash;%2$d gösteriliyor',
		'No products were found matching your selection.' => 'Seçiminize uyan ürün bulunamadı.',
		'Description'                                    => 'Açıklama',
		'Additional information'                         => 'Ek bilgi',
		'Reviews'                                        => 'Yorumlar',
		'Reviews (%d)'                                   => 'Yorumlar (%d)',
		'Related products'                               => 'Benzer ürünler',
		'There are no payment methods available. Please contact us for help placing your order.' => 'Kullanılabilir ödeme yöntemi yok. Demo bakiyeyle ödeme için giriş yapın; bakiyeniz sepet tutarına yetmiyorsa sepetinizi azaltın.',
		'Category:'                                      => 'Kategori:',
		'Categories:'                                    => 'Kategoriler:',
		'Tag:'                                           => 'Etiket:',
		'Tags:'                                          => 'Etiketler:',
		'SKU:'                                           => 'Stok kodu:',
		'Quantity'                                       => 'Adet',
		'Previous'                                       => 'Önceki',
		'Next'                                           => 'Sonraki',
		'View cart'                                      => 'Sepeti gör',
		'%s has been added to your cart.'                => '%s sepete eklendi.',
		'&ldquo;%s&rdquo; has been added to your cart.'  => '&ldquo;%s&rdquo; sepete eklendi.',
		// Üst bar: hesap ve mini sepet.
		'Login'                                          => 'Giriş',
		'My Account'                                     => 'Hesabım',
		'My account'                                     => 'Hesabım',
		'Number of items in the cart: %d'                => 'Sepetteki ürün sayısı: %d',
		'Number of items in the cart: %1$d. Total price of %2$s' => 'Sepetteki ürün sayısı: %1$d. Toplam: %2$s',
		'Your cart'                                      => 'Sepetiniz',
		'Your cart (%d item)'                            => 'Sepetiniz (%d ürün)',
		'Your cart (%d items)'                           => 'Sepetiniz (%d ürün)',
		'View my cart'                                   => 'Sepeti gör',
		'Go to checkout'                                 => 'Ödemeye geç',
		'Start shopping'                                 => 'Alışverişe başla',
		'Your cart is currently empty!'                  => 'Sepetiniz şu an boş.',
		'Your cart is currently empty.'                  => 'Sepetiniz şu an boş.',
		// Sepet.
		'Cart'                                           => 'Sepet',
		'Product'                                        => 'Ürün',
		'Products'                                       => 'Ürünler',
		'Price'                                          => 'Fiyat',
		'Total'                                          => 'Toplam',
		'Subtotal'                                       => 'Ara toplam',
		'Cart totals'                                    => 'Sepet toplamı',
		'Estimated total'                                => 'Tahmini toplam',
		'Remove item'                                    => 'Ürünü çıkar',
		'Remove %s from cart'                            => '%s ürününü sepetten çıkar',
		'Proceed to Checkout'                            => 'Ödemeye geç',
		'Proceed to checkout'                            => 'Ödemeye geç',
		'Add coupons'                                    => 'Kupon ekle',
		'Add a coupon'                                   => 'Kupon ekle',
		'Apply'                                          => 'Uygula',
		'Delivery'                                       => 'Teslimat',
		'Shipping'                                       => 'Kargo',
		'Free'                                           => 'Ücretsiz',
		'Taxes'                                          => 'Vergiler',
		'New in store'                                   => 'Mağazada yeni',
		'Return to shop'                                 => 'Mağazaya dön',
		// Ödeme.
		'Checkout'                                       => 'Ödeme',
		'Contact information'                            => 'İletişim bilgileri',
		'Email address'                                  => 'E-posta adresi',
		'Billing address'                                => 'Fatura adresi',
		'Shipping address'                               => 'Teslimat adresi',
		'Payment options'                                => 'Ödeme seçenekleri',
		'Place Order'                                    => 'Siparişi ver',
		'Place order'                                    => 'Siparişi ver',
		'Order summary'                                  => 'Sipariş özeti',
		'Add a note to your order'                       => 'Siparişe not ekle',
		'Return to Cart'                                 => 'Sepete dön',
		'First name'                                     => 'Ad',
		'Last name'                                      => 'Soyad',
		'Address'                                        => 'Adres',
		'Apartment, suite, etc. (optional)'              => 'Daire, kat vb. (isteğe bağlı)',
		'City'                                           => 'İlçe / şehir',
		'Province'                                       => 'İl',
		'Postal code'                                    => 'Posta kodu',
		'Phone (optional)'                               => 'Telefon (isteğe bağlı)',
		'Phone'                                          => 'Telefon',
		'Country/Region'                                 => 'Ülke / bölge',
		'Use same address for billing'                   => 'Fatura için aynı adresi kullan',
		'Apartment, suite, etc.'                         => 'Daire, kat vb.',
		'+ Add %s'                                       => '+ %s ekle',
		'Select a %s'                                    => '%s seçin',
		'Edit'                                           => 'Düzenle',
		'%d item'                                        => '%d ürün',
		'%d items'                                       => '%d ürün',
		'Total price for <quantity/> <productName/> item: <price/>'  => '<productName/> (<quantity/> adet) toplamı: <price/>',
		'Total price for <quantity/> <productName/> items: <price/>' => '<productName/> (<quantity/> adet) toplamı: <price/>',
		'By proceeding with your purchase you agree to our %1$s and %2$s' => 'Siparişi vererek %1$s ve %2$s metinlerini kabul etmiş olursunuz.',
		'Terms and Conditions'                           => 'Satış Koşulları',
		'Privacy Policy'                                 => 'Gizlilik Politikası',
		'Create an account with %s'                      => '%s hesabı oluştur',
		'You are currently checking out as a guest.'     => 'Misafir olarak sipariş veriyorsunuz.',
		'Log in'                                         => 'Giriş yap',
		'Shipping options'                               => 'Kargo seçenekleri',
		'Order received'                                 => 'Sipariş alındı',
		'Thank you. Your order has been received.'       => 'Teşekkürler, siparişiniz alındı.',
		'Order number:'                                  => 'Sipariş no:',
		'Date:'                                          => 'Tarih:',
		'Total:'                                         => 'Toplam:',
		'Payment method:'                                => 'Ödeme yöntemi:',
		'Order details'                                  => 'Sipariş ayrıntıları',
		// Hesabım.
		'Dashboard'                                      => 'Özet',
		'Orders'                                         => 'Siparişler',
		'Downloads'                                      => 'İndirmeler',
		'Addresses'                                      => 'Adresler',
		'Account details'                                => 'Hesap bilgileri',
		'Log out'                                        => 'Çıkış',
		'Username or email address'                      => 'Kullanıcı adı veya e-posta',
		'Password'                                       => 'Şifre',
		'Required'                                       => 'Zorunlu',
		'Remember me'                                    => 'Beni hatırla',
		'Lost your password?'                            => 'Şifrenizi mi unuttunuz?',
		'Order'                                          => 'Sipariş',
		'Date'                                           => 'Tarih',
		'Status'                                         => 'Durum',
		'Actions'                                        => 'İşlemler',
		'View'                                           => 'Görüntüle',
		'Completed'                                      => 'Tamamlandı',
		'Processing'                                     => 'Hazırlanıyor',
		'Pending payment'                                => 'Ödeme bekleniyor',
		'On hold'                                        => 'Beklemede',
		'Cancelled'                                      => 'İptal edildi',
		'Refunded'                                       => 'İade edildi',
		'%1$s for %2$s item'                             => '%2$s ürün, %1$s',
		'%1$s for %2$s items'                            => '%2$s ürün, %1$s',
		// Sepet/ödeme bloğu uyarıları ve hesap oluşturma (resmî paket bazı sürümlerde bunları içermiyor).
		'Please fix the following error before continuing' => 'Devam etmeden önce lütfen şu hatayı düzeltin',
		'Please fix the following errors before continuing' => 'Devam etmeden önce lütfen şu hataları düzeltin',
		'Create a password'                              => 'Şifre oluşturun',
		'Password strength'                              => 'Şifre gücü',
		'There are no payment methods available. This may be an error on our side. Please contact us if you need any help placing your order.' => 'Kullanılabilir ödeme yöntemi yok. Demo bakiyeyle ödeme için giriş yapın; bakiyeniz sepet tutarına yetmiyorsa sepetinizi azaltın.',
		'Category:'                                      => 'Kategori:',
		'Categories:'                                    => 'Kategoriler:',
		'Tag:'                                           => 'Etiket:',
		'Tags:'                                          => 'Etiketler:',
	);
	return $map;
}

function helpnest_demo_tr_translate( $translation, $text, $domain ) {
	if ( 'woocommerce' !== $domain ) {
		return $translation;
	}
	$map = helpnest_demo_tr_map();
	return isset( $map[ $text ] ) ? $map[ $text ] : $translation;
}
add_filter( 'gettext', 'helpnest_demo_tr_translate', 20, 3 );
add_filter( 'gettext_with_context', function ( $translation, $text, $context, $domain ) {
	return helpnest_demo_tr_translate( $translation, $text, $domain );
}, 20, 4 );
add_filter( 'ngettext', function ( $translation, $single, $plural, $number, $domain ) {
	return helpnest_demo_tr_translate( $translation, 1 === (int) $number ? $single : $plural, $domain );
}, 20, 5 );
add_filter( 'ngettext_with_context', function ( $translation, $single, $plural, $number, $context, $domain ) {
	return helpnest_demo_tr_translate( $translation, 1 === (int) $number ? $single : $plural, $domain );
}, 20, 6 );

// Sepet ve ödeme blokları metinlerini JavaScript'te çevirir: aynı tablo Jed biçiminde her WooCommerce betiğine verilir.
add_filter( 'pre_load_script_translations', function ( $translations, $file, $handle, $domain ) {
	if ( 'woocommerce' !== $domain ) {
		return $translations;
	}
	$map      = helpnest_demo_tr_map();
	$messages = array( '' => array( 'domain' => 'messages', 'lang' => 'tr_TR', 'plural-forms' => 'nplurals=2; plural=(n > 1);' ) );
	foreach ( $map as $en => $tr ) {
		$messages[ $en ] = array( $tr );
	}
	// Çoğul metinlerde Jed tekil anahtarın altında [tekil, çoğul] bekler.
	$plurals = array(
		'%d item'                    => '%d items',
		'Your cart (%d item)'        => 'Your cart (%d items)',
		'%1$s for %2$s item'         => '%1$s for %2$s items',
		'Total price for <quantity/> <productName/> item: <price/>' => 'Total price for <quantity/> <productName/> items: <price/>',
	);
	foreach ( $plurals as $one => $many ) {
		$messages[ $one ] = array( $map[ $one ], $map[ $many ] );
	}
	return wp_json_encode( array( 'locale_data' => array( 'messages' => $messages ) ) );
}, 20, 4 );

// Blok temada ürün sayfasındaki kategori/etiket satırı (core/post-terms) önekini şablondan sabit İngilizce alır.
add_filter( 'render_block_core/post-terms', function ( $html ) {
	return strtr( $html, array( 'Categories:' => 'Kategoriler:', 'Category:' => 'Kategori:', 'Tags:' => 'Etiketler:', 'Tag:' => 'Etiket:' ) );
} );
