<?php
/**
 * WP-CLI olmadan kurulum (CLI'dan): php wp-kur.php <site> <adım> [...].
 *   install <başlık> <kullanıcı> <şifre> <e-posta>   WordPress tablolarını kurar
 *   setup                                          WooCommerce + HelpNest'i etkinleştirir, TRY/TR, kalıcı bağlantılar
 *   option <ad>                                    seçenek değerini yazdırır
 *   pages                                          demo/sayfalar/*.html → sayfa ve yazılar (Prompt 05) + şifreli/taslak/özel test sayfaları
 *   page-edit <slug> <eski> <yeni>                 sayfa metninde değiştirme (save_post kancası tetiklenir)
 *
 * @package HelpNest
 */

if ( PHP_SAPI !== 'cli' ) {
	exit( 1 );
}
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
if ( 'new-order' === $step ) {
	// Test (Prompt 04): test müşterisine Domates içeren yeni bir tamamlanmış sipariş açar.
	$user  = get_user_by( 'email', 'musteri@helpnest.local' );
	$found = wc_get_products( array( 'name' => 'Domates', 'limit' => 1 ) );
	if ( ! $user || ! $found ) { fwrite( STDERR, "önce seed çalıştırın\n" ); exit( 2 ); }
	$order = wc_create_order( array( 'customer_id' => $user->ID ) );
	$order->add_product( $found[0], 1 );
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
