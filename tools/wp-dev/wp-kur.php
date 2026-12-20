<?php
/**
 * WP-CLI olmadan kurulum (CLI'dan): php wp-kur.php <site> <adım> [...].
 *   install <başlık> <kullanıcı> <şifre> <e-posta>   WordPress tablolarını kurar
 *   setup                                          WooCommerce + HelpNest'i etkinleştirir, TRY/TR, kalıcı bağlantılar
 *   option <ad>                                    seçenek değerini yazdırır
 *   pages                                          demo/sayfalar/*.html → sayfa ve yazılar (Prompt 05) + şifreli/taslak/özel test sayfaları
 *   page-edit <slug> <eski> <yeni>                 sayfa metninde değiştirme (save_post kancası tetiklenir)
 *   products <csv>                                 WooCommerce içe aktarma CSV'si (SKU ile ekle/güncelle; Prompt 06 kataloğu)
 *   import-orders <json> [limit]                   SENTETİK siparişler (generate_orders.py --woo-json); her siparişte _helpnest_synthetic=1
 *   count-synthetic                                sentetik sipariş sayısı
 *   demo-vitrin                                    demo vitrin dosyalarını günceller
 *
 * @package HelpNest
 */

if ( PHP_SAPI !== 'cli' ) {
	exit( 1 );
}
// Kurulum adımları komut satırından çalışır; ortak.ps1'deki max_execution_time=120 web sunucusu içindir. Uzun adımlar
// (ör. demo-siparisler: 12 aylık ~7.000 sentetik sipariş) 120 saniyede kesilip yarım kalmasın.
set_time_limit( 0 );
$site = $argv[1];
$step = $argv[2];
$_SERVER['HTTP_HOST']   = parse_url( getenv( 'HELPNEST_WP_URL' ) ?: 'http://127.0.0.1:8090', PHP_URL_HOST ) . ':' . ( parse_url( getenv( 'HELPNEST_WP_URL' ) ?: 'http://127.0.0.1:8090', PHP_URL_PORT ) ?: 80 );
$_SERVER['REQUEST_URI'] = '/';
$_SERVER['SERVER_PROTOCOL'] = 'HTTP/1.1';

if ( 'install' === $step ) {
	define( 'WP_INSTALLING', true );
	require $site . '/wp-load.php';
	require_once ABSPATH . 'wp-admin/includes/upgrade.php';
	if ( is_blog_installed() ) {
		echo "zaten kurulu\n";
		exit( 0 );
	}
	$result = wp_install( $argv[3], $argv[4], $argv[6], false, '', wp_slash( $argv[5] ), file_exists( WP_CONTENT_DIR . '/languages/tr_TR.mo' ) ? 'tr_TR' : '' );
	echo 'kuruldu: kullanıcı ', $result['user_id'], "\n";
	exit( 0 );
}

require $site . '/wp-load.php';
require_once ABSPATH . 'wp-admin/includes/plugin.php';

if ( 'setup' === $step ) {
	foreach ( array( 'woocommerce/woocommerce.php', 'helpnest/helpnest.php' ) as $plugin ) {
		if ( ! is_plugin_active( $plugin ) ) {
			$r = activate_plugin( $plugin );
			if ( is_wp_error( $r ) ) {
				fwrite( STDERR, $plugin . ': ' . $r->get_error_message() . "\n" );
				exit( 2 );
			}
		}
		echo 'etkin: ', $plugin, "\n";
	}
	if ( class_exists( 'WC_Install' ) ) {
		WC_Install::install();
	}
	// HPOS: yeni kurulumda sipariş yokken açılır (tablolar oluşturulur, eşzamanlama kapalı). Eklenti HPOS uyumlu bildirir.
	$sync = 'Automattic\WooCommerce\Internal\DataStores\Orders\DataSynchronizer';
	if ( function_exists( 'wc_get_container' ) && class_exists( $sync ) && ! wc_get_orders( array( 'limit' => 1, 'return' => 'ids' ) ) ) {
		wc_get_container()->get( $sync )->create_database_tables();
		update_option( 'woocommerce_custom_orders_table_enabled', 'yes' );
		update_option( 'woocommerce_custom_orders_table_data_sync_enabled', 'no' );
	}
	update_option( 'permalink_structure', '/%postname%/' );
	update_option( 'woocommerce_currency', 'TRY' );
	update_option( 'woocommerce_default_country', 'TR:TR34' );
	update_option( 'woocommerce_price_thousand_sep', '.' );
	update_option( 'woocommerce_price_decimal_sep', ',' );
	update_option( 'woocommerce_onboarding_profile', array( 'skipped' => true ) );
	update_option( 'woocommerce_task_list_hidden', 'yes' );
	update_option( 'woocommerce_coming_soon', 'no' );
	update_option( 'woocommerce_store_pages_only', 'no' );
	update_option( 'blogdescription', 'HelpNest geliştirme mağazası' );
	if ( wp_get_theme( 'twentytwentyfive' )->exists() ) {
		switch_theme( 'twentytwentyfive' );
	}
	flush_rewrite_rules();
	echo 'HPOS: ', get_option( 'woocommerce_custom_orders_table_enabled' ), "\n";
	exit( 0 );
}

if ( 'seed' === $step ) {
// Test verisi (sentetik): birkaç ürün, bir müşteri ve onun bir siparişi. Tekrar çalıştırılırsa yinelenmez.
$products = array( array( 'Domates', '69.90' ), array( 'Muz', '79.90' ), array( 'Elma', '44.90' ), array( 'Salatalık', '39.90' ), array( 'Marul', '29.90' ) );
$ids      = array();
foreach ( $products as $p ) {
$found = wc_get_products( array( 'name' => $p[0], 'limit' => 1 ) );
if ( $found ) { $ids[] = $found[0]->get_id(); continue; }
$prod = new WC_Product_Simple();
$prod->set_name( $p[0] ); $prod->set_regular_price( $p[1] ); $prod->set_manage_stock( true ); $prod->set_stock_quantity( 50 ); $prod->set_status( 'publish' );
$ids[] = $prod->save();
}
$email = 'musteri@helpnest.local';
$user  = get_user_by( 'email', $email );
$pass  = $argv[3] ?? wp_generate_password( 16, false );
if ( ! $user ) {
$uid = wc_create_new_customer( $email, 'musteri', $pass, array( 'first_name' => 'Ayşe', 'last_name' => 'Test' ) );
if ( is_wp_error( $uid ) ) { fwrite( STDERR, $uid->get_error_message() . "\n" ); exit( 2 ); }
} else { $uid = $user->ID; wp_set_password( $pass, $uid ); }
$orders = wc_get_orders( array( 'customer_id' => $uid, 'limit' => 1 ) );
if ( ! $orders ) {
$order = wc_create_order( array( 'customer_id' => $uid ) );
$order->add_product( wc_get_product( $ids[0] ), 2 );
$order->add_product( wc_get_product( $ids[1] ), 1 );
$order->set_billing_email( $email ); $order->set_billing_first_name( 'Ayşe' ); $order->set_billing_country( 'TR' );
$order->calculate_totals();
$order->update_status( 'processing' );
$oid = $order->get_id();
} else { $oid = $orders[0]->get_id(); }
echo "musteri={$uid} siparis={$oid} sifre={$pass}\n";
exit( 0 );
}

if ( 'complete' === $step ) {
	// Test: müşterinin siparişini "tamamlandı" yapar (iade süresi bugünden başlar).
	$order = wc_get_order( (int) $argv[3] );
	$order->update_status( 'completed' );
	echo 'tamamlandi=', $order->get_id(), ' ', $order->get_date_completed(), "\n";
	exit( 0 );
}
if ( 'products' === $step ) {
	$fh = fopen( $argv[3], 'r' );
	$head = fgetcsv( $fh, 0, ',', '"', '\\' );
	$n = 0;
	while ( ( $row = fgetcsv( $fh, 0, ',', '"', '\\' ) ) !== false ) {
		if ( count( $row ) !== count( $head ) ) { continue; }
		$r  = array_combine( $head, $row );
		if ( ! in_array( $r['SKU'], $kapsam, true ) ) { continue; }
		$id = wc_get_product_id_by_sku( $r['SKU'] );
		$p  = $id ? wc_get_product( $id ) : new WC_Product_Simple();
		$p->set_sku( $r['SKU'] ); $p->set_name( $r['Name'] ); $p->set_status( 'publish' ); $p->set_short_description( $r['Short description'] ); $p->set_description( $r['Description'] );
		$p->set_regular_price( $r['Regular price'] ); $p->set_manage_stock( true ); $p->set_stock_quantity( (int) $r['Stock'] );
		$cat = get_term_by( 'name', $r['Categories'], 'product_cat' );
		if ( ! $cat ) { $t = wp_insert_term( $r['Categories'], 'product_cat' ); $cat_id = is_wp_error( $t ) ? 0 : $t['term_id']; } else { $cat_id = $cat->term_id; }
		if ( $cat_id ) { $p->set_category_ids( array( $cat_id ) ); }
		$tag_ids = array();
		foreach ( array_filter( array_map( 'trim', explode( ',', $r['Tags'] ) ) ) as $tag ) {
			$t = get_term_by( 'name', $tag, 'product_tag' );
			if ( ! $t ) { $t = wp_insert_term( $tag, 'product_tag' ); $tag_ids[] = is_wp_error( $t ) ? 0 : $t['term_id']; } else { $tag_ids[] = $t->term_id; }
		}
		$p->set_tag_ids( array_filter( $tag_ids ) );
		$p->save();
		$n++;
	}
	echo 'urun=', $n, "\n";
	exit( 0 );
}
if ( 'import-orders' === $step ) {
	// SENTETİK siparişler: misafir, kişisel bilgi yok; tarih geçmişe çekilir, durum tamamlandı. Webhook'lar tetiklenmesin diye
	// HelpNest kancaları bu adımda çalışmaz (yalnızca toplu veri aktarımı).
	$list  = json_decode( file_get_contents( $argv[3] ), true );
	$limit = isset( $argv[4] ) ? (int) $argv[4] : 300;
	$done  = 0;
	add_filter( 'woocommerce_webhook_should_deliver', '__return_false' );
	foreach ( array_slice( $list, -$limit ) as $o ) {
		$existing = wc_get_orders( array( 'limit' => 1, 'return' => 'ids', 'meta_key' => '_helpnest_synthetic_ref', 'meta_value' => (string) $o['ref'] ) );
		if ( $existing ) { continue; }
		$order = wc_create_order();
		foreach ( $o['lines'] as $l ) {
			$pid = wc_get_product_id_by_sku( $l['sku'] );
			if ( $pid ) { $order->add_product( wc_get_product( $pid ), (int) $l['qty'] ); }
		}
		if ( ! $order->get_items() ) { $order->delete( true ); continue; }
		$order->set_date_created( strtotime( $o['created_at'] . ' UTC' ) );
		$order->update_meta_data( '_helpnest_synthetic', '1' );
		$order->update_meta_data( '_helpnest_synthetic_ref', (string) $o['ref'] );
		$order->update_meta_data( '_helpnest_customer_hash', (string) $o['customer_hash'] );
		$order->calculate_totals();
		$order->set_status( 'completed' );
		$order->save();
		$done++;
	}
	echo 'siparis=', $done, "\n";
	exit( 0 );
}
if ( 'count-synthetic' === $step ) {
	echo 'sentetik=', count( wc_get_orders( array( 'limit' => -1, 'return' => 'ids', 'meta_key' => '_helpnest_synthetic', 'meta_value' => '1' ) ) ), "\n";
	exit( 0 );
}
if ( 'new-order' === $step ) {
	// Test (Prompt 04): test müşterisine Domates içeren yeni bir tamamlanmış sipariş açar.
	$user  = get_user_by( 'email', getenv( 'HELPNEST_MUSTERI' ) ?: 'musteri@helpnest.local' );
	$found = isset( $argv[3] ) ? array_filter( array( wc_get_product( wc_get_product_id_by_sku( $argv[3] ) ) ) ) : wc_get_products( array( 'name' => 'Domates', 'limit' => 1 ) );
	if ( ! $user || ! $found ) { fwrite( STDERR, "önce seed çalıştırın\n" ); exit( 2 ); }
	$order = wc_create_order( array( 'customer_id' => $user->ID ) );
	$order->add_product( reset( $found ), 1 );
	$order->set_billing_email( 'musteri@helpnest.local' ); $order->set_billing_first_name( 'Ayşe' ); $order->set_billing_country( 'TR' );
	$order->calculate_totals();
	$order->update_status( 'completed' );
	echo 'siparis=', $order->get_id(), "\n";
	exit( 0 );
}
if ( 'pages' === $step ) {
	// Test/demo (Prompt 05): ortak sayfa kaynağı tools/wp-dev/demo/sayfalar. noindex sayfası Yoast meta alanıyla işaretlenir.
	$n = 0;
	foreach ( glob( __DIR__ . '/demo/sayfalar/*.html' ) as $file ) {
		$text  = file_get_contents( $file );
		$slug  = basename( $file, '.html' );
		$title = preg_match( '/<!--\s*baslik:\s*(.*?)\s*-->/u', $text, $m ) ? $m[1] : $slug;
		$type  = preg_match( '/<!--\s*tur:\s*post\s*-->/', $text ) ? 'post' : 'page';
		$body  = trim( preg_replace( '/<!--.*?-->\s*/s', '', $text ) );
		$found = get_posts( array( 'name' => $slug, 'post_type' => $type, 'post_status' => 'any', 'numberposts' => 1 ) );
		$args  = array( 'post_title' => $title, 'post_name' => $slug, 'post_content' => $body, 'post_status' => 'publish', 'post_type' => $type );
		if ( $found ) {
			$args['ID'] = $found[0]->ID;
			$id         = wp_update_post( wp_slash( $args ) );
		} else {
			$id = wp_insert_post( wp_slash( $args ) );
		}
		if ( false !== strpos( $text, '<!-- noindex -->' ) ) {
			update_post_meta( $id, '_yoast_wpseo_meta-robots-noindex', '1' );
		}
		$n++;
	}
	$extra = array(
		array( 'hn-sifreli', 'Şifreli sayfa', 'publish', 'gizli123' ),
		array( 'hn-taslak', 'Taslak sayfa', 'draft', '' ),
		array( 'hn-ozel', 'Özel sayfa', 'private', '' ),
	);
	foreach ( $extra as $e ) {
		if ( ! get_posts( array( 'name' => $e[0], 'post_type' => 'page', 'post_status' => 'any', 'numberposts' => 1 ) ) ) {
			wp_insert_post( array( 'post_title' => $e[1], 'post_name' => $e[0], 'post_content' => '<p>Bu sayfa HelpNest tarafından öğrenilmemeli: gizli bilgi.</p>', 'post_status' => $e[2], 'post_type' => 'page', 'post_password' => $e[3] ) );
		}
	}
	echo 'sayfa=', $n, "\n";
	exit( 0 );
}
if ( 'page-edit' === $step ) {
	$found = get_posts( array( 'name' => $argv[3], 'post_type' => array( 'page', 'post' ), 'post_status' => 'publish', 'numberposts' => 1 ) );
	if ( ! $found ) { fwrite( STDERR, "sayfa yok\n" ); exit( 2 ); }
	$content = str_replace( $argv[4], $argv[5], $found[0]->post_content );
	wp_update_post( wp_slash( array( 'ID' => $found[0]->ID, 'post_content' => $content ) ) );
	echo 'duzenlendi=', $found[0]->ID, "\n";
	exit( 0 );
}
// ---------- Prompt 09: demo mağaza (tools/wp-dev/demo-kur.ps1) ----------
if ( 'demo-ayar' === $step ) {
	// Yalnızca çevrimdışı ödeme: havale/EFT (örnek IBAN). Kapıda ödeme kapalı: mağaza sayfası "kapıda ödeme yok" diyor, ödeme ekranı da aynısını göstermeli.
	update_option( 'show_avatars', 0 ); // internetsiz sunum: Gravatar (dis adres) istenmez
	update_option( 'blogname', 'Gazi Manav' );
	update_option( 'blogdescription', 'Taze meyve ve sebze, kapınıza kadar. Örnek demo sitesidir.' );
	update_option( 'woocommerce_cod_settings', array( 'enabled' => 'no', 'title' => 'Kapıda ödeme', 'description' => 'Siparişinizi teslim alırken nakit ya da kartla ödeyebilirsiniz.', 'enable_for_methods' => array(), 'enable_for_virtual' => 'no' ) );
	update_option( 'woocommerce_bacs_settings', array( 'enabled' => 'yes', 'title' => 'Havale / EFT', 'description' => 'Ödemeniz hesabımıza geçtikten sonra siparişiniz hazırlanır. (Örnek: gerçek bir IBAN değildir.)',
		'account_details' => array( array( 'account_name' => 'Manavınız (örnek)', 'bank_name' => 'Örnek Banka', 'iban' => 'TR00 0000 0000 0000 0000 0000 00', 'account_number' => '', 'sort_code' => '', 'bic' => '' ) ) ) );
	foreach ( array( 'cheque', 'paypal', 'stripe' ) as $g ) { $o = get_option( "woocommerce_{$g}_settings" ); if ( is_array( $o ) ) { $o['enabled'] = 'no'; update_option( "woocommerce_{$g}_settings", $o ); } }
	update_option( 'woocommerce_cheque_settings', array( 'enabled' => 'no' ) );
	update_option( 'woocommerce_enable_guest_checkout', 'yes' );
	update_option( 'woocommerce_manage_stock', 'yes' );
	echo "ayar tamam\n";
	exit( 0 );
}
if ( 'demo-urunler' === $step ) {
	// <csv> <gorsel klasoru>: mağazada görsel modelin (fotoğraflı iade) tanıdığı ürünlerden 10'u satılır (kudret narı ve bamya satılmaz); kategori, etiket, açıklama,
	// stok, fiyat, görsel. CSV'nin geri kalanı ML verisi ve testler için durur. Eski örnek ürünler (SKU'suz) ve kapsam dışı ürünler silinir.
	require_once ABSPATH . 'wp-admin/includes/image.php'; require_once ABSPATH . 'wp-admin/includes/file.php'; require_once ABSPATH . 'wp-admin/includes/media.php';
	$kapsam = array( 'HN-ELMA', 'HN-MUZ', 'HN-PORTAKAL', 'HN-CILEK', 'HN-MANGO', 'HN-DOMATES', 'HN-SALATALIK', 'HN-DOLMALIK-BIBER', 'HN-HAVUC', 'HN-PATATES' );
	$silinen = 0;
	foreach ( wc_get_products( array( 'limit' => -1, 'status' => array( 'publish', 'draft', 'private', 'pending' ), 'return' => 'objects' ) ) as $old ) {
		if ( '' === $old->get_sku() || ( 0 === strpos( $old->get_sku(), 'HN-' ) && ! in_array( $old->get_sku(), $kapsam, true ) ) ) {
			$thumb = $old->get_image_id(); $old->delete( true ); $silinen++;
			if ( $thumb ) { wp_delete_attachment( $thumb, true ); }
		}
	}
	$fh = fopen( $argv[3], 'r' ); $head = fgetcsv( $fh, 0, ',', '"', '\\' ); $n = 0; $up = wp_upload_dir();
	while ( ( $row = fgetcsv( $fh, 0, ',', '"', '\\' ) ) !== false ) {
		if ( count( $row ) !== count( $head ) ) { continue; }
		$r  = array_combine( $head, $row );
		if ( ! in_array( $r['SKU'], $kapsam, true ) ) { continue; }
		$id = wc_get_product_id_by_sku( $r['SKU'] );
		$p  = $id ? wc_get_product( $id ) : new WC_Product_Simple();
		$p->set_sku( $r['SKU'] ); $p->set_name( $r['Name'] ); $p->set_status( 'publish' ); $p->set_short_description( $r['Short description'] ); $p->set_description( $r['Description'] );
		$p->set_regular_price( $r['Regular price'] ); $p->set_manage_stock( true ); $p->set_stock_quantity( (int) $r['Stock'] );
		$cat = get_term_by( 'name', $r['Categories'], 'product_cat' );
		$cat_id = $cat ? $cat->term_id : ( ( $t = wp_insert_term( $r['Categories'], 'product_cat' ) ) && ! is_wp_error( $t ) ? $t['term_id'] : 0 );
		if ( $cat_id ) { $p->set_category_ids( array( $cat_id ) ); }
		$tag_ids = array();
		foreach ( array_filter( array_map( 'trim', explode( ',', $r['Tags'] ) ) ) as $tag ) {
			$t = get_term_by( 'name', $tag, 'product_tag' );
			if ( ! $t ) { $t = wp_insert_term( $tag, 'product_tag' ); $tag_ids[] = is_wp_error( $t ) ? 0 : $t['term_id']; } else { $tag_ids[] = $t->term_id; }
		}
		$p->set_tag_ids( array_filter( $tag_ids ) );
		$pid = $p->save();
		$img = rtrim( $argv[4], '/\\' ) . '/' . strtolower( substr( $r['SKU'], 3 ) ) . '.png';
		if ( file_exists( $img ) && ! has_post_thumbnail( $pid ) ) {
			$dest = $up['path'] . '/' . basename( $img ); copy( $img, $dest );
			$att = wp_insert_attachment( array( 'post_mime_type' => 'image/png', 'post_title' => $r['Name'], 'post_status' => 'inherit' ), $dest, $pid );
			wp_update_attachment_metadata( $att, wp_generate_attachment_metadata( $att, $dest ) );
			update_post_meta( $att, '_wp_attachment_image_alt', $r['Name'] );
			set_post_thumbnail( $pid, $att );
		}
		$n++;
	}
	echo 'urun=', $n, ' silinen=', $silinen, "\n";
	exit( 0 );
}
if ( 'demo-sayfalar' === $step ) {
	// demo/sayfalar/*.html (test sayfaları hariç) + KVKK aydınlatma metni (taslak notuyla). Menüye ana sayfalar eklenir.
	$n = 0;
	foreach ( glob( __DIR__ . '/demo/sayfalar/*.html' ) as $file ) {
		$text = file_get_contents( $file );
		if ( false !== strpos( $text, '<!-- test -->' ) ) { continue; }
		$slug  = basename( $file, '.html' );
		$title = preg_match( '/<!--\s*baslik:\s*(.*?)\s*-->/u', $text, $m ) ? $m[1] : $slug;
		$type  = preg_match( '/<!--\s*tur:\s*post\s*-->/', $text ) ? 'post' : 'page';
		$body  = trim( preg_replace( '/<!--.*?-->\s*/s', '', $text ) );
		$found = get_posts( array( 'name' => $slug, 'post_type' => $type, 'post_status' => 'any', 'numberposts' => 1 ) );
		$args  = array( 'post_title' => $title, 'post_name' => $slug, 'post_content' => $body, 'post_status' => 'publish', 'post_type' => $type );
		if ( $found ) { $args['ID'] = $found[0]->ID; wp_update_post( wp_slash( $args ) ); } else { wp_insert_post( wp_slash( $args ) ); }
		$n++;
	}
	$md = file_get_contents( __DIR__ . '/../../docs/kvkk/aydinlatma-metni.md' );
	$html = '<p><strong>Örnek metin, hukuki onaydan geçmedi.</strong> Bu sayfa demo içindir; gerçek bir mağaza yayımlamadan önce bir avukata onaylatılmalıdır.</p>';
	foreach ( preg_split( '/\R\R+/', trim( $md ) ) as $block ) {
		$block = trim( $block );
		if ( '' === $block || '---' === $block || 0 === strpos( $block, '# ' ) ) { continue; }
		$block = esc_html( $block );
		$block = preg_replace( '/\*\*(.+?)\*\*/u', '<strong>$1</strong>', $block );
		$html .= '<p>' . nl2br( $block ) . '</p>';
	}
	$found = get_posts( array( 'name' => 'gizlilik-ve-kvkk', 'post_type' => 'page', 'post_status' => 'any', 'numberposts' => 1 ) );
	$args  = array( 'post_title' => 'Gizlilik ve KVKK Aydınlatma', 'post_name' => 'gizlilik-ve-kvkk', 'post_content' => $html, 'post_status' => 'publish', 'post_type' => 'page' );
	if ( $found ) { $args['ID'] = $found[0]->ID; wp_update_post( wp_slash( $args ) ); } else { wp_insert_post( wp_slash( $args ) ); }
	echo 'sayfa=', $n + 1, "\n";
	exit( 0 );
}
if ( 'demo-gorunum' === $step ) {
	// [kaynak dil klasörü]: site dili Türkçe, mağaza metinleri Türkçe (mu-plugin), sade menü, ana sayfa mağaza. İnternet gerekmez:
	// WordPress çekirdeği ve tema çevirileri yerel kaynak kurulumdan kopyalanır (varsa); WooCommerce metinleri demo eklentisinden gelir.
	$src = isset( $argv[3] ) ? rtrim( $argv[3], '/\\' ) : '';
	$dst = WP_CONTENT_DIR . '/languages';
	$copied = 0;
	if ( '' !== $src && is_dir( $src ) ) {
		foreach ( array( '', '/themes' ) as $sub ) {
			wp_mkdir_p( $dst . $sub );
			foreach ( glob( $src . $sub . '/*tr_TR*' ) as $f ) {
				if ( is_file( $f ) && ( '' === $sub || 0 === strpos( basename( $f ), 'twentytwentyfive-' ) ) ) { copy( $f, $dst . $sub . '/' . basename( $f ) ); $copied++; }
			}
		}
	}
	update_option( 'WPLANG', 'tr_TR' );
	// Manav yalnızca Türkiye'ye satar: ödeme sayfasında 250 ülkelik liste yerine Türkiye.
	update_option( 'woocommerce_allowed_countries', 'specific' );
	update_option( 'woocommerce_specific_allowed_countries', array( 'TR' ) );
	update_option( 'woocommerce_ship_to_countries', '' );
	wp_mkdir_p( WPMU_PLUGIN_DIR );
	copy( __DIR__ . '/demo/helpnest-demo-tr.php', WPMU_PLUGIN_DIR . '/helpnest-demo-tr.php' );
	// WooCommerce sayfa başlıkları (adresler değişmez: /cart/, /checkout/, /my-account/).
	foreach ( array( 'shop' => 'Mağaza', 'cart' => 'Sepet', 'checkout' => 'Ödeme', 'myaccount' => 'Hesabım' ) as $key => $title ) {
		$id = wc_get_page_id( $key );
		if ( $id > 0 ) { wp_update_post( array( 'ID' => $id, 'post_title' => $title ) ); }
	}
	// WordPress'in örnek sayfası ve ilk yazısı demoda yer almaz (çöp kutusuna).
	foreach ( array( array( 'ornek-sayfa', 'page' ), array( 'sample-page', 'page' ), array( 'hello-world', 'post' ), array( 'merhaba-dunya', 'post' ) ) as $p ) {
		foreach ( get_posts( array( 'name' => $p[0], 'post_type' => $p[1], 'post_status' => 'any', 'numberposts' => 1 ) ) as $old ) { wp_trash_post( $old->ID ); }
	}
	// Ana sayfa mağaza listesi; menü yalnızca müşterinin işine yarayan sayfalar (sepet ve hesap üst barda simge olarak zaten var).
	update_option( 'show_on_front', 'page' );
	update_option( 'page_on_front', wc_get_page_id( 'shop' ) );
	$links = '';
	foreach ( array( 'shop' => 'Mağaza', 'kargo-ve-teslimat' => 'Kargo ve Teslimat', 'iade-ve-degisim' => 'İade ve Değişim', 'sss' => 'Sık Sorulan Sorular', 'hakkimizda' => 'Hakkımızda', 'iletisim' => 'İletişim' ) as $slug => $label ) {
		$id = 'shop' === $slug ? wc_get_page_id( 'shop' ) : ( ( $pg = get_page_by_path( $slug ) ) ? $pg->ID : 0 );
		if ( $id > 0 ) {
			$links .= '<!-- wp:navigation-link ' . wp_json_encode( array( 'label' => $label, 'type' => 'page', 'id' => $id, 'url' => get_permalink( $id ), 'kind' => 'post-type' ) ) . ' /-->';
		}
	}
	$navs = get_posts( array( 'post_type' => 'wp_navigation', 'post_status' => 'publish', 'numberposts' => -1 ) );
	if ( $navs ) {
		foreach ( $navs as $nav ) { wp_update_post( wp_slash( array( 'ID' => $nav->ID, 'post_content' => $links ) ) ); }
	} else {
		wp_insert_post( wp_slash( array( 'post_type' => 'wp_navigation', 'post_status' => 'publish', 'post_title' => 'Ana menü', 'post_content' => $links ) ) );
	}
	echo 'gorunum tamam dil_dosyasi=', $copied, "\n";
	exit( 0 );
}
if ( in_array( $step, array( 'demo-vitrin', 'demo-manav' ), true ) ) {
	$source = __DIR__ . '/demo';
	$target = WPMU_PLUGIN_DIR . '/manav-vitrin';
	if ( ! wp_mkdir_p( $target ) ) {
		fwrite( STDERR, "Demo vitrin klasörü oluşturulamadı.\n" );
		exit( 1 );
	}
	foreach ( array( 'vitrin.php', 'vitrin.css', 'kapali-manav.webp' ) as $asset ) {
		if ( ! copy( $source . '/manav-vitrin/' . $asset, $target . '/' . $asset ) ) {
			fwrite( STDERR, "Demo vitrin dosyası kurulamadı: $asset\n" );
			exit( 1 );
		}
	}
	if ( ! copy( $source . '/helpnest-demo-manav.php', WPMU_PLUGIN_DIR . '/helpnest-demo-manav.php' ) ) {
		fwrite( STDERR, "Demo mağaza eklentisi kurulamadı.\n" );
		exit( 1 );
	}
	update_option( 'blogname', 'Gazi Manav' );
	foreach ( array( 'hakkimizda', 'kargo-ve-teslimat' ) as $slug ) {
		$page = get_page_by_path( $slug );
		if ( $page && false !== strpos( $page->post_content, 'Manavınız' ) ) {
			$content = str_replace( 'Manavınız', 'Gazi Manav', $page->post_content );
			wp_update_post( wp_slash( array( 'ID' => $page->ID, 'post_content' => $content ) ) );
		}
	}
	if ( 'demo-vitrin' === $step ) {
		echo "Demo vitrin dosyaları güncellendi.\n";
		exit( 0 );
	}
}
if ( 'demo-manav' === $step ) {
	// <demo/fotograflar klasörü>: baslat.bat'taki eski "Manavınız" mağazasının deneyimi (demo/helpnest-demo-manav.php): demo bakiye ile
	// ödeme (tek ödeme yöntemi), kargo 49,90 TL / 250 TL üstü ücretsiz, HOSGELDIN25 ve KAL30 kuponları, 10 ürünün gerçek fotoğrafları,
	// pilot vitrin. Tekrar çalıştırılabilir; var olan kurulumda veri silmeden uygulanır.
	require_once ABSPATH . 'wp-admin/includes/image.php'; require_once ABSPATH . 'wp-admin/includes/file.php'; require_once ABSPATH . 'wp-admin/includes/media.php';
	// Ödeme: yalnızca demo bakiye (Manavınız'daki gibi); hesap gerekir, kayıt formunda şifre müşteri tarafından belirlenir.
	update_option( 'woocommerce_helpnest_bakiye_settings', array( 'enabled' => 'yes', 'title' => 'Demo bakiye', 'description' => 'Tutar bakiyenizden düşer. Yeni hesaplara deneme için 1.000 TL bakiye tanımlanır.' ) );
	foreach ( array( 'cod', 'bacs', 'cheque' ) as $g ) { $o = get_option( "woocommerce_{$g}_settings" ); $o = is_array( $o ) ? $o : array(); $o['enabled'] = 'no'; update_option( "woocommerce_{$g}_settings", $o ); }
	update_option( 'woocommerce_gateway_order', array( 'helpnest_bakiye' => 0 ) );
	update_option( 'woocommerce_enable_guest_checkout', 'no' );
	update_option( 'woocommerce_enable_checkout_login_reminder', 'yes' );
	update_option( 'woocommerce_enable_signup_and_login_from_checkout', 'yes' );
	update_option( 'woocommerce_enable_myaccount_registration', 'yes' );
	update_option( 'woocommerce_registration_generate_username', 'no' );
	update_option( 'timezone_string', 'Europe/Istanbul' ); update_option( 'gmt_offset', '' );   // sipariş tarihleri Türkiye saatiyle   // e-postasız kayıt: müşteri kullanıcı adı seçer
	update_option( 'woocommerce_registration_generate_password', 'no' );
	// Kargo: Türkiye bölgesi, sabit 49,90 TL; 250 TL ve üzeri ücretsiz (Manavınız commerce_policy: shipping 4990, free_shipping 25000).
	$zone = null;
	foreach ( WC_Shipping_Zones::get_zones() as $z ) { if ( 'Türkiye' === $z['zone_name'] ) { $zone = new WC_Shipping_Zone( $z['id'] ); } }
	if ( ! $zone ) { $zone = new WC_Shipping_Zone(); $zone->set_zone_name( 'Türkiye' ); $zone->add_location( 'TR', 'country' ); $zone->save(); }
	$have = array();
	foreach ( $zone->get_shipping_methods() as $m ) { $have[ $m->id ] = $m->get_instance_id(); }
	foreach ( array( 'flat_rate' => array( 'title' => 'Kargo', 'tax_status' => 'none', 'cost' => '49.90' ), 'free_shipping' => array( 'title' => 'Ücretsiz kargo', 'requires' => 'min_amount', 'min_amount' => '250', 'ignore_discounts' => 'no' ) ) as $method => $settings ) {
		$iid = $have[ $method ] ?? $zone->add_shipping_method( $method );
		update_option( "woocommerce_{$method}_{$iid}_settings", $settings );
	}
	// Kuponlar (Manavınız store_campaigns).
	foreach ( array( array( 'hosgeldin25', 25, 250, 'Sepette 25 TL İndirim: 250 TL ve üzeri alışverişlerde 25 TL indirim.' ), array( 'kal30', 30, 150, 'Sana Özel 30 TL Sadakat Kuponu: bir sonraki siparişinde geçerli 30 TL indirim.' ) ) as $c ) {
		$cid = wc_get_coupon_id_by_code( $c[0] );
		$coupon = new WC_Coupon( $cid ? $cid : 0 );
		$coupon->set_code( $c[0] ); $coupon->set_discount_type( 'fixed_cart' ); $coupon->set_amount( $c[1] ); $coupon->set_minimum_amount( $c[2] );
		$coupon->set_usage_limit_per_user( 1 ); $coupon->set_individual_use( true ); $coupon->set_description( $c[3] ); $coupon->save();
	}
	// Gerçek ürün fotoğrafları (demo/fotograflar; kaynak ve lisans: demo/fotograflar/KAYNAKLAR.md) 10 ürünün öne çıkan görseli olur.
	// Fotoğrafı olmayan ürün çizim görselinde kalır.
	$img_dir = isset( $argv[3] ) ? rtrim( $argv[3], '/\\' ) : '';
	$photos = 0; $up = wp_upload_dir();
	// CC BY-SA fotoğraflar: yazar ve lisans görsel altyazısında (kaynaklar: demo/fotograflar/KAYNAKLAR.md).
	$credit = array(
		'strawberry'  => 'Fotoğraf: Rlaferla, Wikimedia Commons, CC BY-SA 3.0 (kırpıldı)',
		'mango'       => 'Fotoğraf: Savita Sawant, Wikimedia Commons, CC BY-SA 4.0 (kırpıldı)',
		'bellpepper'  => 'Fotoğraf: Kham Tran, Wikimedia Commons, CC BY-SA 3.0 (kırpıldı)',
	);
	foreach ( array( 'HN-DOMATES' => 'tomato', 'HN-HAVUC' => 'carrot', 'HN-SALATALIK' => 'cucumber', 'HN-PATATES' => 'potato', 'HN-PORTAKAL' => 'orange', 'HN-ELMA' => 'apple', 'HN-MUZ' => 'banana',
		'HN-CILEK' => 'strawberry', 'HN-MANGO' => 'mango', 'HN-DOLMALIK-BIBER' => 'bellpepper' ) as $sku => $file ) {
		$pid = wc_get_product_id_by_sku( $sku ); $src = $img_dir . '/' . $file . '.jpg';
		if ( ! $pid ) { continue; }
		// Ürünler "Varsayılan sıralama"da en başta ve öne çıkan ürün olarak listelenir.
		wp_update_post( array( 'ID' => $pid, 'menu_order' => -1 ) ); $prod = wc_get_product( $pid ); $prod->set_featured( true ); $prod->save();
		if ( '' === $img_dir || ! file_exists( $src ) ) { continue; }
		$thumb = get_post_thumbnail_id( $pid );
		if ( $thumb && 'manav-' . $file . '.jpg' === basename( (string) get_attached_file( $thumb ) ) ) { continue; }
		$dest = $up['path'] . '/manav-' . $file . '.jpg'; copy( $src, $dest );
		$name = get_the_title( $pid );
		$att  = wp_insert_attachment( array( 'post_mime_type' => 'image/jpeg', 'post_title' => $name, 'post_excerpt' => $credit[ $file ] ?? '', 'post_status' => 'inherit' ), $dest, $pid );
		wp_update_attachment_metadata( $att, wp_generate_attachment_metadata( $att, $dest ) );
		update_post_meta( $att, '_wp_attachment_image_alt', $name );
		set_post_thumbnail( $pid, $att );
		$photos++;
	}
	// Ödeme ve Fatura sayfası demo bakiyeyi anlatır (asistan cevaplarını mağaza sayfalarından verir). Kaynak dosya
	// (demo/sayfalar/odeme-ve-fatura.html) testlerin sabit örnek sitesi olduğu için değiştirilmez; yalnızca bu sitede güncellenir.
	$odeme = get_page_by_path( 'odeme-ve-fatura' );
	if ( $odeme ) {
		$html = '<h2>Ödeme yöntemleri</h2>'
			. '<p>Bu örnek mağazada ödemeler yalnızca hesabınızdaki demo bakiye ile yapılır; gerçek para hareketi yoktur.</p>'
			. '<p>Her yeni hesaba deneme için 1.000 TL bakiye tanımlanır. Güncel bakiyeniz üst barda ve Hesabım sayfasında görünür.</p>'
			. '<p>Sipariş verirken tutar bakiyenizden hemen düşer. Bakiyeniz sepet tutarına yetmiyorsa sipariş verilemez.</p>'
			. '<p>Sipariş vermek için giriş yapmanız gerekir; misafir olarak sipariş verilemez.</p>'
			. '<p>Kapıda ödeme, havale/EFT, kredi kartı ve banka kartı seçeneğimiz bulunmuyor; bu yüzden taksit seçeneği de yok.</p>'
			. '<p>İptal edilen siparişlerin tutarı ve onaylanan iadeler bakiyenize geri yüklenir.</p>'
			. '<h2>Fatura</h2>'
			. '<p>Her sipariş için e-arşiv fatura düzenlenir ve sipariş e-posta adresinize gönderilir.</p>'
			. '<p>Kurumsal fatura istiyorsanız ödeme adımında şirket unvanı, vergi dairesi ve vergi numarasını girmeniz gerekir.</p>'
			. '<h2>Ödeme güvenliği</h2>'
			. '<p>Demo bakiye ile ödemede kart bilgisi istenmez ve saklanmaz.</p>';
		wp_update_post( wp_slash( array( 'ID' => $odeme->ID, 'post_content' => $html ) ) );
	}
	// SSS: bu mağazada en az sipariş tutarı yok. demo/sayfalar/sss.html testlerin sabit örnek sitesi olduğu için değişmez; yalnızca bu sitede güncellenir.
	$sss = get_page_by_path( 'sss' );
	if ( $sss ) {
		$c = preg_replace( "/<p>En az sipariş tutarımız 100 TL'dir;[^<]*<\/p>/u", '<p>En az sipariş tutarı yoktur; her tutarda sipariş verebilirsiniz. Kargo ücreti 49,90 TL\'dir, 250 TL ve üzeri siparişlerde kargo ücretsizdir.</p>', $sss->post_content );
		if ( $c && $c !== $sss->post_content ) { wp_update_post( wp_slash( array( 'ID' => $sss->ID, 'post_content' => $c ) ) ); }
	}
	// İade ve Değişim: bu mağazada yapay zekâ onaylı otomatik iade ve "ürünün tamamı" kuralı. demo/sayfalar/iade-ve-degisim.html
	// testlerin sabit örnek sitesi olduğu için değişmez; yalnızca bu sitede güncellenir.
	$iade_pg = get_page_by_path( 'iade-ve-degisim' );
	if ( $iade_pg ) {
		$html = '<h2>Taze ürünlerde fotoğraflı iade</h2>'
			. '<p>Teslimden itibaren 48 saat (2 gün) içinde fotoğraflı kalite iade talebi oluşturulabilir.</p>'
			. '<p>İade talebini Hesabım sayfasındaki İade taleplerim bölümünden ya da sohbet asistanından açabilirsiniz.</p>'
			. '<p>Her ürün için o ürünü açıkça gösteren en az bir fotoğraf yüklemeniz gerekir; en fazla üç fotoğraf ekleyebilirsiniz.</p>'
			. '<h2>Çürük ürünün tamamı iade edilir</h2>'
			. '<p>Bir üründen tek bir parça bile çürük ya da ezik çıkarsa o ürünün siparişteki miktarının tamamının bedelini iade ederiz; gram ya da adet hesabı yapılmaz.</p>'
			. '<p>Örneğin 2 kg elma, 3 kg muz ve 4 kg patates aldıysanız ve elmalardan biri çürük çıktıysa 2 kg elmanın tamamının bedeli iade edilir; muz ve patates iade edilmez.</p>'
			. '<h2>Talebiniz nasıl değerlendirilir</h2>'
			. '<p>Fotoğrafı yapay zekâ inceler; ürün eşleşir ve bozulma görülürse talep beklemeden onaylanır ve tutar demo bakiyenize geri yüklenir.</p>'
			. '<p>Yapay zekânın emin olamadığı talepleri mağaza ekibimiz inceler.</p>'
			. '<p>Bozulmuş taze ürünü geri göndermeniz istenmez; fotoğraf yeterlidir.</p>'
			. '<h2>Değişim</h2>'
			. '<p>Taze ürünlerde değişim yapılmaz; sorunlu ürün için iade talebi açıp yeni sipariş verebilirsiniz.</p>';
		wp_update_post( wp_slash( array( 'ID' => $iade_pg->ID, 'post_content' => $html ) ) );
	}
	// Kampanyalar sayfası: sohbet asistanı kupon sorularını (HOSGELDIN25, KAL30) siteyi öğrenirken bu sayfadan cevaplar.
	$kamp = array(
		'post_title'   => 'Kampanyalar ve Kuponlar',
		'post_name'    => 'kampanyalar-ve-kuponlar',
		'post_status'  => 'publish',
		'post_type'    => 'page',
		'post_content' => '<h2>Geçerli kuponlar</h2>'
			. '<p>HOSGELDIN25 kuponu 250 TL ve üzeri sepetlerde 25 TL indirim sağlar.</p>'
			. '<p>KAL30 kuponu 150 TL ve üzeri sepetlerde 30 TL indirim sağlar.</p>'
			. '<p>Her kupon her müşteri hesabında yalnızca bir kez kullanılabilir ve aynı siparişte tek kupon geçerlidir.</p>'
			. '<p>Kupon kodunu sepet ya da ödeme sayfasındaki "Kupon ekle" alanına yazmanız yeterlidir.</p>'
			. '<h2>Ücretsiz kargo</h2>'
			. '<p>Kargo ücreti 49,90 TL\'dir; 250 TL ve üzeri siparişlerde kargo ücretsizdir.</p>'
			. '<h2>Demo bakiye</h2>'
			. '<p>Her yeni hesaba 1.000 TL demo bakiye tanımlanır. Güncel bakiyenizi üst bardaki hesap simgesinin yanında ve Hesabım sayfasında görebilirsiniz.</p>',
	);
	$kf  = get_page_by_path( 'kampanyalar-ve-kuponlar' );
	$kid = $kf ? $kf->ID : 0;
	if ( $kid ) { $kamp['ID'] = $kid; wp_update_post( wp_slash( $kamp ) ); } else { $kid = (int) wp_insert_post( wp_slash( $kamp ) ); }
	// Menüye "Kampanyalar" bağlantısı (demo-gorunum menüyü bu sayfa yokken kurar; yoksa Mağaza'nın ardına eklenir).
	if ( $kid ) {
		$link = '<!-- wp:navigation-link ' . wp_json_encode( array( 'label' => 'Kampanyalar', 'type' => 'page', 'id' => $kid, 'url' => get_permalink( $kid ), 'kind' => 'post-type' ) ) . ' /-->';
		foreach ( get_posts( array( 'post_type' => 'wp_navigation', 'post_status' => 'publish', 'numberposts' => -1 ) ) as $nav ) {
			if ( false !== strpos( $nav->post_content, '"id":' . $kid . ',' ) ) { continue; }
			$c   = $nav->post_content;
			$pos = strpos( $c, '/-->' );
			$c   = false === $pos ? $link . $c : substr( $c, 0, $pos + 4 ) . $link . substr( $c, $pos + 4 );
			wp_update_post( wp_slash( array( 'ID' => $nav->ID, 'post_content' => $c ) ) );
		}
	}
	// Kayıt ve ödeme formlarındaki gizlilik metni kurulumda İngilizce kaydedilir; Türkçe yapılır.
	update_option( 'woocommerce_registration_privacy_policy_text', 'Kişisel verileriniz bu sitedeki deneyiminizi desteklemek, hesabınıza erişimi yönetmek ve [privacy_policy] sayfasında açıklanan diğer amaçlar için kullanılır.' );
	update_option( 'woocommerce_checkout_privacy_policy_text', 'Kişisel verileriniz siparişinizi işlemek, bu sitedeki deneyiminizi desteklemek ve [privacy_policy] sayfasında açıklanan diğer amaçlar için kullanılır.' );
	flush_rewrite_rules();
	echo 'manav tamam foto=', $photos, "\n";
	exit( 0 );
}
if ( 'dil-paketi' === $step ) {
	// Resmî Türkçe dil paketleri (WordPress çekirdeği, WooCommerce, tema): sepet/ödeme bloklarındaki ve hesap menüsündeki İngilizce
	// metinler ("Subtotal", "Log out", kupon hataları…) bunlarla Türkçeleşir. İnternet yalnızca bu adımda gerekir; inen dosyalar
	// wp-content/languages altında kalır, sunum internetsiz çalışır. İnternet yoksa uyarı verip çıkar (kurulumu durdurmaz).
	if ( ! defined( 'FS_METHOD' ) ) { define( 'FS_METHOD', 'direct' ); }
	require_once ABSPATH . 'wp-admin/includes/file.php'; require_once ABSPATH . 'wp-admin/includes/misc.php';
	require_once ABSPATH . 'wp-admin/includes/translation-install.php'; require_once ABSPATH . 'wp-admin/includes/class-wp-upgrader.php';
	require_once ABSPATH . 'wp-admin/includes/plugin.php'; require_once ABSPATH . 'wp-admin/includes/update.php';
	WP_Filesystem();
	$core = wp_download_language_pack( 'tr_TR' );
	if ( ! $core ) { fwrite( STDERR, "dil paketi indirilemedi (internet yok?); mevcut çeviriler kullanılacak\n" ); exit( 0 ); }
	// WPLANG yalnızca dil dosyası diskte varsa kabul edilir; bu yüzden indirmeden sonra ayarlanır.
	update_option( 'WPLANG', 'tr_TR' );
	switch_to_locale( 'tr_TR' );
	delete_site_transient( 'update_plugins' ); delete_site_transient( 'update_themes' );
	wp_update_plugins(); wp_update_themes();
	$updates = wp_get_translation_updates();
	$n = 0;
	if ( $updates ) {
		$up = new Language_Pack_Upgrader( new Automatic_Upgrader_Skin() );
		$res = $up->bulk_upgrade( $updates, array( 'clear_update_cache' => true ) );
		$n = is_array( $res ) ? count( array_filter( $res, function ( $r ) { return $r && ! is_wp_error( $r ); } ) ) : 0;
	}
	echo 'dil cekirdek=', $core, ' paket=', $n, "\n";
	exit( 0 );
}
if ( 'demo-hesaplar' === $step ) {
	// <sifre dosyasi> [ortak şifre]: 5 demo müşteri (şifre verilmezse rastgele; dosya git dışında) ve her birine iade süresi içinde tamamlanmış örnek sipariş.
	$lines = array();
	for ( $i = 1; $i <= 5; $i++ ) {
		$email = "musteri{$i}@helpnest.local"; $user = get_user_by( 'email', $email ); $pass = isset( $argv[4] ) && '' !== $argv[4] ? $argv[4] : wp_generate_password( 14, false );
		if ( ! $user ) { $uid = wc_create_new_customer( $email, "musteri{$i}", $pass, array( 'first_name' => 'Örnek', 'last_name' => "Müşteri {$i}" ) ); } else { $uid = $user->ID; wp_set_password( $pass, $uid ); }
		$lines[] = "musteri{$i}={$email} sifre={$pass}";
		add_filter( 'pre_wp_mail', '__return_false' ); add_filter( 'woocommerce_can_reduce_order_stock', '__return_false' ); add_filter( 'woocommerce_webhook_should_deliver', '__return_false' );
		$o = new WC_Order(); $o->set_customer_id( $uid ); $o->set_created_via( 'helpnest-demo' ); $tot = 0;
		foreach ( array( 'HN-DOMATES' => 2, 'HN-MUZ' => 1, 'HN-ELMA' => 2 ) as $sku => $q ) {
			$prod = wc_get_product( wc_get_product_id_by_sku( $sku ) ); if ( ! $prod ) { continue; }
			$it = new WC_Order_Item_Product(); $it->set_product( $prod ); $it->set_quantity( $q ); $it->set_subtotal( $q * (float) $prod->get_price() ); $it->set_total( $q * (float) $prod->get_price() ); $o->add_item( $it ); $tot += $q * (float) $prod->get_price();
		}
		$o->set_total( $tot ); $o->set_billing_email( $email ); $o->set_billing_first_name( 'Örnek' ); $o->set_billing_country( 'TR' ); $o->set_payment_method( 'cod' ); $o->set_status( 'completed' );
		$o->set_date_created( time() - 3600 * 5 ); $o->set_date_completed( time() - 3600 ); $o->update_meta_data( '_helpnest_synthetic', '1' ); $o->save();
	}
	file_put_contents( $argv[3], implode( "\n", $lines ) . "\n" );
	echo 'hesap=5', "\n";
	exit( 0 );
}
if ( 'demo-siparisler' === $step ) {
	// <json> [son N sipariş]: SENTETİK 12 aylık geçmiş (generate_orders.py). Misafir sipariş, kişisel bilgi yok, _helpnest_synthetic=1.
	// Hız: toplu işlem (tek commit), e-posta/stok/webhook/analitik kancaları kapalı (yalnızca bu içe aktarma sürecinde).
	global $wpdb;
	$list = json_decode( file_get_contents( $argv[3] ), true ); $limit = isset( $argv[4] ) ? (int) $argv[4] : 0;
	if ( $limit > 0 ) { $list = array_slice( $list, -$limit ); }
	add_filter( 'pre_wp_mail', '__return_false' ); add_filter( 'woocommerce_can_reduce_order_stock', '__return_false' ); add_filter( 'woocommerce_webhook_should_deliver', '__return_false' );
	foreach ( array( 'woocommerce_new_order', 'woocommerce_update_order', 'woocommerce_order_status_changed', 'woocommerce_order_status_completed' ) as $h ) { remove_all_actions( $h ); }
	wp_defer_term_counting( true ); wp_suspend_cache_invalidation( true );
	$prods = array(); foreach ( wc_get_products( array( 'limit' => -1, 'return' => 'objects' ) ) as $pr ) { $prods[ $pr->get_sku() ] = $pr; }
	$done = 0; $t0 = microtime( true ); $wpdb->query( 'START TRANSACTION' );
	foreach ( $list as $i => $o ) {
		$ord = new WC_Order(); $ord->set_created_via( 'helpnest-demo' ); $tot = 0;
		foreach ( $o['lines'] as $l ) {
			if ( ! isset( $prods[ $l['sku'] ] ) ) { continue; }
			$p = $prods[ $l['sku'] ]; $it = new WC_Order_Item_Product(); $line = (int) $l['qty'] * (float) $p->get_price();
			$it->set_product( $p ); $it->set_quantity( (int) $l['qty'] ); $it->set_subtotal( $line ); $it->set_total( $line ); $ord->add_item( $it ); $tot += $line;
		}
		if ( ! $ord->get_items() ) { continue; }
		$ord->set_total( $tot ); $ord->set_payment_method( 'cod' ); $ord->set_date_created( strtotime( $o['created_at'] . ' UTC' ) ); $ord->set_status( 'completed' );
		$ord->update_meta_data( '_helpnest_synthetic', '1' ); $ord->update_meta_data( '_helpnest_synthetic_ref', (string) $o['ref'] ); $ord->save(); $done++;
		if ( 0 === $done % 500 ) { $wpdb->query( 'COMMIT' ); $wpdb->query( 'START TRANSACTION' ); }
	}
	$wpdb->query( 'COMMIT' );
	printf( "siparis=%d sure=%.1fsn\n", $done, microtime( true ) - $t0 );
	exit( 0 );
}
if ( 'demo-yorumlar' === $step ) {
	// <sample.json>: SENTETİK ürün yorumları (ml/insights/make_sample.py); yorumcu adı "Örnek müşteri", e-posta yok, _helpnest_synthetic=1.
	$s = json_decode( file_get_contents( $argv[3] ), true ); $map = array( 'Domates' => 'HN-DOMATES', 'Muz' => 'HN-MUZ', 'Çilek' => 'HN-CILEK', 'Elma' => 'HN-ELMA', 'Salatalık' => 'HN-SALATALIK', 'Portakal' => 'HN-PORTAKAL' );
	add_filter( 'pre_wp_mail', '__return_false' ); $n = 0;
	foreach ( $s['reviews'] as $r ) {
		$pid = wc_get_product_id_by_sku( $map[ $r['product'] ] ?? '' ); if ( ! $pid ) { continue; }
		$at  = gmdate( 'Y-m-d H:i:s', time() - 86400 * (int) $r['offset'] - 3600 * ( $n % 20 ) );
		$cid = wp_insert_comment( array( 'comment_post_ID' => $pid, 'comment_author' => 'Örnek müşteri', 'comment_author_email' => '', 'comment_content' => $r['text'], 'comment_type' => 'review',
			'comment_approved' => 1, 'comment_date' => get_date_from_gmt( $at ), 'comment_date_gmt' => $at ) );
		if ( $cid ) { add_comment_meta( $cid, 'rating', (int) $r['rating'] ); add_comment_meta( $cid, '_helpnest_synthetic', '1' ); $n++; }
	}
	echo 'yorum=', $n, "\n";
	exit( 0 );
}
if ( 'refund' === $step ) {
	// Test: mağaza sahibinin WooCommerce iade ekranında yaptığı işlemin karşılığı (wc_create_refund, ödeme ağ geçidi yok).
	$order  = wc_get_order( (int) $argv[3] );
	$refund = wc_create_refund( array( 'order_id' => $order->get_id(), 'amount' => $argv[4], 'reason' => 'HelpNest e2e', 'refund_payment' => false ) );
	if ( is_wp_error( $refund ) ) { fwrite( STDERR, $refund->get_error_message() . "\n" ); exit( 2 ); }
	echo 'iade=', $refund->get_id(), "\n";
	exit( 0 );
}
if ( 'option' === $step ) {
	echo maybe_serialize( get_option( $argv[3] ) ), "\n";
	exit( 0 );
}
fwrite( STDERR, "bilinmeyen adım\n" );
exit( 1 );
