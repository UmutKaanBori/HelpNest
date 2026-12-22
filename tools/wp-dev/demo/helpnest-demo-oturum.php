<?php
/**
 * Plugin Name: HelpNest demo – ayrı ve uzun ömürlü oturumlar
 * Description: Aynı tarayıcıda yönetici ile müşteri oturumunu ayırır: mağazada hesap açmak, giriş veya çıkış yapmak /wp-admin oturumunu düşürmez.
 *              Girişler 1 yıl geçerlidir (tarayıcılar çerezi en fazla ~400 gün saklar). tools/wp-dev/ortak.ps1 (Start-Web) her başlatmada
 *              wp-content/mu-plugins klasörüne kopyalar. Yalnızca yerel demo içindir; gerçek mağazada bu kadar uzun oturum kullanılmaz.
 *
 * @package HelpNest
 */

defined( 'ABSPATH' ) || exit;

/** İstek yönetim tarafından mı geliyor? REST, admin-ajax ve çıkış isteklerinde isteği yapan sayfaya (Referer) bakılır. */
function helpnest_demo_yonetim_istegi() {
	// phpcs:disable WordPress.Security
	$path  = (string) parse_url( $_SERVER['REQUEST_URI'] ?? '', PHP_URL_PATH );
	$from  = (string) parse_url( $_SERVER['HTTP_REFERER'] ?? '', PHP_URL_PATH );
	$admin = 0 === strpos( $from, '/wp-admin' );
	if ( '/wp-login.php' === $path ) {
		return 'logout' !== ( $_REQUEST['action'] ?? '' ) || $admin;
	}
	if ( '/wp-admin/admin-ajax.php' === $path || 0 === strpos( $path, '/wp-json' ) || isset( $_GET['rest_route'] ) ) {
		return $admin;
	}
	// phpcs:enable
	return '/wp-admin' === $path || 0 === strpos( $path, '/wp-admin/' ) || 0 === strpos( $path, '/wc-auth/' );
}

// WordPress çerez adlarını mu-plugin'lerden sonra tanımlar (wp_cookie_constants); yönetim isteklerinde önce biz tanımlarız.
define( 'HELPNEST_DEMO_YONETIM', helpnest_demo_yonetim_istegi() );
define( 'HELPNEST_DEMO_CEREZ', md5( (string) get_option( 'siteurl' ) ) );
if ( HELPNEST_DEMO_YONETIM ) {
	define( 'AUTH_COOKIE', 'wordpress_yonetim_' . HELPNEST_DEMO_CEREZ );
	define( 'SECURE_AUTH_COOKIE', 'wordpress_yonetim_sec_' . HELPNEST_DEMO_CEREZ );
	define( 'LOGGED_IN_COOKIE', 'wordpress_yonetim_giris_' . HELPNEST_DEMO_CEREZ );
}

// Yönetici, mağazanın Hesabım sayfasından girerse yönetim oturumu da açılır.
if ( ! HELPNEST_DEMO_YONETIM ) {
	add_action( 'set_auth_cookie', function ( $cookie, $expire, $expiration, $user_id ) {
		if ( user_can( $user_id, 'manage_woocommerce' ) ) {
			setcookie( 'wordpress_yonetim_' . HELPNEST_DEMO_CEREZ, $cookie, $expire, ADMIN_COOKIE_PATH, COOKIE_DOMAIN, false, true );
		}
	}, 10, 4 );
	add_action( 'set_logged_in_cookie', function ( $cookie, $expire, $expiration, $user_id ) {
		if ( user_can( $user_id, 'manage_woocommerce' ) ) {
			setcookie( 'wordpress_yonetim_giris_' . HELPNEST_DEMO_CEREZ, $cookie, $expire, COOKIEPATH, COOKIE_DOMAIN, false, true );
		}
	}, 10, 4 );
}

// Müşteri wp-login.php'den girerse yönetici oturumunun yerine geçmesin: Hesabım sayfasına yönlendirilir.
add_filter( 'authenticate', function ( $user ) {
	if ( HELPNEST_DEMO_YONETIM && $user instanceof WP_User && ! user_can( $user, 'edit_posts' ) && ! user_can( $user, 'manage_woocommerce' ) ) {
		return new WP_Error( 'helpnest_demo_musteri', 'Bu sayfa mağaza yönetimi içindir. Müşteri girişi: <a href="' . esc_url( home_url( '/my-account/' ) ) . '">Hesabım</a>' );
	}
	return $user;
}, 100 );

// ---------- Uzun ömür ----------
add_filter( 'auth_cookie_expiration', function () { return YEAR_IN_SECONDS; }, 100 );
// Açık bırakılan sayfadaki form ve istek anahtarları (nonce) ertesi gün de geçerli kalır.
add_filter( 'nonce_life', function () { return 30 * DAY_IN_SECONDS; }, 100 );
// "Beni hatırla" işaretlenmese de çerez tarayıcı kapanınca silinmez.
if ( isset( $_POST['log'] ) || isset( $_POST['login'] ) ) { // phpcs:ignore WordPress.Security.NonceVerification
	$_POST['rememberme'] = 'forever';
}
