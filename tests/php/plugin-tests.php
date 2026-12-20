<?php
// HelpNest eklentisi (1.0) için WordPress'siz birim testleri: saf fonksiyonlar ve 0.2.0 ayarlarından geçiş.
// Kullanım: php tests/php/plugin-tests.php   (çıkış kodu 0 = hepsi geçti)
// İmza uyumu: php tests/php/plugin-tests.php sign <gizli> <yöntem> <yol> <zaman> <nonce> <gövde>
define( 'ABSPATH', __DIR__ );
$GLOBALS['hn_options'] = array();
function get_option( $k, $d = false ) { return array_key_exists( $k, $GLOBALS['hn_options'] ) ? $GLOBALS['hn_options'][ $k ] : $d; }
function update_option( $k, $v, $a = null ) { $GLOBALS['hn_options'][ $k ] = $v; return true; }
function add_option( $k, $v, $d = '', $a = 'yes' ) { $GLOBALS['hn_options'][ $k ] = $v; $GLOBALS['hn_autoload'][ $k ] = $a; return true; }
function delete_option( $k ) { unset( $GLOBALS['hn_options'][ $k ] ); return true; }
function wp_parse_args( $a, $d ) { return array_merge( $d, $a ); }
function sanitize_text_field( $s ) { return trim( strip_tags( (string) $s ) ); }
require __DIR__ . '/../../adapters/woocommerce-plugin/helpnest/includes/functions.php';
require __DIR__ . '/../../adapters/woocommerce-plugin/helpnest/includes/class-helpnest-settings.php';

if ( isset( $argv[1] ) && 'sign' === $argv[1] ) {
	echo helpnest_request_signature( $argv[2], $argv[3], $argv[4], (int) $argv[5], $argv[6], $argv[7] );
	exit( 0 );
}

if ( isset( $argv[1] ) && 'cart' === $argv[1] ) {
	// Prompt 06 uyumu: HelpNest'in ürettiği sepet belirtecini doğrular: php plugin-tests.php cart <gizli> <belirteç> <zaman>
	echo json_encode( helpnest_verify_cart_token( $argv[2], $argv[3], (int) $argv[4] ) );
	exit( 0 );
}
$fails = 0; $n = 0;
function check( $ok, $what ) { global $fails, $n; $n++; if ( ! $ok ) { $fails++; } echo ( $ok ? 'PASS ' : 'FAIL ' ), $what, "\n"; }

check( 'https://app.helpnest.example' === helpnest_normalize_server_url( 'https://app.helpnest.example/' ), 'server URL is normalized' );
check( 'http://127.0.0.1:5095' === helpnest_normalize_server_url( 'http://127.0.0.1:5095' ), 'local HTTP server URL is allowed' );
check( '' === helpnest_normalize_server_url( 'http://evil.example' ), 'remote HTTP server URL is rejected' );
check( '' === helpnest_normalize_server_url( 'https://u:p@x.example' ) && '' === helpnest_normalize_server_url( 'https://x.example/path?q=1' ), 'server URL with credentials, path or query is rejected' );
check( 'read' === helpnest_rest_permission_for_level( 'order_read' ) && 'read' === helpnest_rest_permission_for_level( 'catalog_only' ) && 'read_write' === helpnest_rest_permission_for_level( 'return_request' ),
	'REST key permission follows the action level (write only for return requests)' );
check( helpnest_valid_proxy_path( 'api/inbox' ) && ! helpnest_valid_proxy_path( 'api/../team' ) && ! helpnest_valid_proxy_path( 'api//x' ) && ! helpnest_valid_proxy_path( 'api/x?y' ), 'proxy path rejects traversal and query injection' );
$sig = helpnest_request_signature( 'k', 'get', '/api/site/v1/status', 100, 'abcd', '' );
check( 64 === strlen( $sig ) && $sig === helpnest_request_signature( 'k', 'GET', '/api/site/v1/status', 100, 'abcd', '' ) && $sig !== helpnest_request_signature( 'k', 'GET', '/api/site/v1/status', 101, 'abcd', '' ),
	'request signature covers method, path and timestamp' );
$tok = helpnest_customer_token( 's', 'HN-AAAA-BBBB-CCCC', 7, ' A@B.c ', 2000000000, 'ff00ff00ff00ff00' );
$p   = json_decode( base64_decode( strtr( explode( '.', $tok )[1], '-_', '+/' ) ), true );
check( 'v1' === explode( '.', $tok )[0] && $p['e'] === hash( 'sha256', 'a@b.c' ) && false === strpos( $tok, 'A@B' ), 'customer key carries only the e-mail hash' );

check( array( 80, 443, 8080, 5095 ) === helpnest_allowed_safe_ports( array( 80, 443, 8080 ), '127.0.0.1', 'http://127.0.0.1:5095' )
	&& array( 80, 443 ) === helpnest_allowed_safe_ports( array( 80, 443 ), 'evil.example', 'http://127.0.0.1:5095' )
	&& array( 443 ) === helpnest_allowed_safe_ports( array( 443 ), 'app.helpnest.example', 'https://app.helpnest.example' ),
	'webhook delivery is allowed only to the connected HelpNest server port' );

// 0.2.0 → 1.0 geçişi
$GLOBALS['hn_options'] = array(
	'helpnest_connector_settings'        => array( 'base_url' => 'http://127.0.0.1:5090', 'widget_key' => 'HN-1234-ABCD-5678', 'enabled' => true ),
	'helpnest_connector_customer_secret' => str_repeat( 'a', 64 ),
);
HelpNest_Settings::maybe_migrate();
$s = HelpNest_Settings::get();
check( 'http://127.0.0.1:5090' === $s['server_url'] && 'HN-1234-ABCD-5678' === $s['widget_key'] && true === $s['enabled'], '0.2.0 settings (server, widget key, show in store) are migrated' );
check( str_repeat( 'a', 64 ) === HelpNest_Settings::secrets()['link_secret'] && 'no' === $GLOBALS['hn_autoload']['helpnest_secrets'], '0.2.0 customer secret is migrated into a non-autoloaded option' );
check( ! HelpNest_Settings::is_connected(), 'migrated install is not treated as connected until one-click connect (no site secret)' );
HelpNest_Settings::update( array( 'widget_key' => 'HN-9999-9999-9999' ) );
HelpNest_Settings::maybe_migrate();
check( 'HN-9999-9999-9999' === HelpNest_Settings::get()['widget_key'], 'migration runs once and does not overwrite later settings' );
HelpNest_Settings::save_secrets( array( 'site_secret' => 'x', 'link_secret' => 'y', 'webhook_secret' => 'z' ) );
HelpNest_Settings::update( array( 'site_id' => 3 ) );
check( HelpNest_Settings::is_connected(), 'site id + server + site secret means connected' );
HelpNest_Settings::clear_connection();
check( ! HelpNest_Settings::is_connected() && false === get_option( 'helpnest_secrets' ) && false === HelpNest_Settings::get()['enabled'], 'clearing the connection deletes secrets and hides the widget' );

// Prompt 06: sepet belirteci (imza, süre, biçim, fiyat yok)
function hn_cart_token( $secret, $p, $q, $x, $n ) {
	$body = 'c1.' . helpnest_base64url( json_encode( array( 'p' => $p, 'q' => $q, 't' => 'tk', 'x' => $x, 'n' => $n ) ) );
	return $body . '.' . hash_hmac( 'sha256', 'cart|' . $body, $secret );
}
$good = hn_cart_token( 'gizli', 42, 2, 2000000000, 'abcdef0123456789' );
$ok   = helpnest_verify_cart_token( 'gizli', $good, 1900000000 );
check( is_array( $ok ) && 42 === $ok['p'] && 2 === $ok['q'] && ! isset( $ok['price'] ), 'valid cart token yields product and quantity only (no price)' );
check( 'imza' === helpnest_verify_cart_token( 'başka', $good, 1900000000 ), 'cart token signed with another secret is rejected' );
check( 'imza' === helpnest_verify_cart_token( 'gizli', substr( $good, 0, -1 ) . ( 'a' === substr( $good, -1 ) ? 'b' : 'a' ), 1900000000 ), 'tampered cart token is rejected' );
check( 'süresi dolmuş' === helpnest_verify_cart_token( 'gizli', $good, 2000000001 ), 'expired cart token is rejected' );
check( 'biçim' === helpnest_verify_cart_token( 'gizli', 'merhaba', 1 ) && 'biçim' === helpnest_verify_cart_token( 'gizli', hn_cart_token( 'gizli', 42, 500, 2000000000, 'abcdef0123456789' ), 1 ), 'unsigned or out-of-range cart token is rejected' );
check( '' === $ok['t'], 'malformed conversation id in a cart token is dropped (short "tk")' );
$setBody = 'c1.' . helpnest_base64url( json_encode( array( 'p' => 42, 'q' => 0, 't' => 'tk', 'x' => 2000000000, 'n' => 'abcdef0123456789', 's' => 1 ) ) );
$setOk   = helpnest_verify_cart_token( 'gizli', $setBody . '.' . hash_hmac( 'sha256', 'cart|' . $setBody, 'gizli' ), 1900000000 );
check( is_array( $setOk ) && true === $setOk['s'] && 0 === $setOk['q'] && false === $ok['s'], 'chat cart sync token may set quantity 0 (remove); a plain add token is not a sync' );
check( 'biçim' === helpnest_verify_cart_token( 'gizli', hn_cart_token( 'gizli', 42, 0, 2000000000, 'abcdef0123456789' ), 1900000000 ), 'a plain add token with quantity 0 is rejected' );
$tb   = 'c1.' . helpnest_base64url( json_encode( array( 'p' => 42, 'q' => 1, 't' => 'abcdef0123456789abcd', 'x' => 2000000000, 'n' => 'abcdef0123456789' ) ) );
$tok  = helpnest_verify_cart_token( 'gizli', $tb . '.' . hash_hmac( 'sha256', 'cart|' . $tb, 'gizli' ), 1900000000 );
check( is_array( $tok ) && 'abcdef0123456789abcd' === $tok['t'], 'cart token carries the conversation id for sales attribution' );

// Satış katkısı: siparişe yazılan görüşme kimlikleri
$many = implode( ',', array_map( function ( $i ) { return 'ticket-000000000' . sprintf( '%02d', $i ); }, range( 1, 12 ) ) );
check( 'aaaaaaaaaaaaaaaa,bbbbbbbbbbbbbbbb' === helpnest_merge_tickets( 'aaaaaaaaaaaaaaaa,<script>,aaaaaaaaaaaaaaaa', 'bbbbbbbbbbbbbbbb' ), 'ticket list drops malformed ids and duplicates' );
check( 10 === count( explode( ',', helpnest_merge_tickets( $many, '' ) ) ) && false !== strpos( helpnest_merge_tickets( $many, '' ), 'ticket-00000000012' ), 'ticket list keeps the newest 10' );

// İade kaydı tutarı: talep tutarı, kalemin iade edilmemiş kısmını aşamaz
check( 5000 === helpnest_refund_amount_kurus( 5000, 12000, 0 ) && 2000 === helpnest_refund_amount_kurus( 5000, 12000, 10000 ) && 0 === helpnest_refund_amount_kurus( 5000, 12000, 12000 ), 'refund record amount is capped at the unrefunded line total' );
echo $fails ? "FAILED: {$fails}/{$n}\n" : "SUCCESS: {$n} plugin tests\n";
exit( $fails ? 1 : 0 );
