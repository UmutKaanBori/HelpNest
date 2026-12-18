<?php
/**
 * Saf yardımcılar: WordPress çağrısı yapmaz, CLI'dan test edilir (tests/php/plugin-tests.php).
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

/** URL güvenli base64. */
function helpnest_base64url( $data ) {
	return rtrim( strtr( base64_encode( $data ), '+/', '-_' ), '=' );
}

/**
 * Sunucu-sunucu isteği imzası. HelpNest tarafı (SiteConnect.Signature) aynı dizgeyi üretir:
 * YÖNTEM\nYOL(+sorgu)\nzaman\nnonce\nsha256(gövde).
 */
function helpnest_request_signature( $secret, $method, $path_and_query, $timestamp, $nonce, $body ) {
	$canonical = strtoupper( $method ) . "\n" . $path_and_query . "\n" . (int) $timestamp . "\n" . $nonce . "\n" . hash( 'sha256', (string) $body );
	return hash_hmac( 'sha256', $canonical, (string) $secret );
}

/**
 * Oturum açmış müşteri anahtarı (0.2.0 ile aynı biçim): v1.{base64url(json)}.{hex(HMAC-SHA256)}.
 * İçerik: widget anahtarı, müşteri kimliği, e-postanın SHA-256 özeti, son kullanma, tek kullanımlık nonce.
 */
function helpnest_customer_token( $secret, $widget_key, $customer_id, $email, $expires, $nonce ) {
	$payload = json_encode(
		array(
			'k' => (string) $widget_key,
			'c' => (int) $customer_id,
			'e' => hash( 'sha256', strtolower( trim( (string) $email ) ) ),
			'x' => (int) $expires,
			'n' => (string) $nonce,
		)
	);
	$body    = 'v1.' . helpnest_base64url( $payload );
	return $body . '.' . hash_hmac( 'sha256', $body, (string) $secret );
}

/** HelpNest sunucu adresi: HTTPS ya da yerel HTTP, yol ve sorgu yok. Geçersizse boş dizge. */
function helpnest_normalize_server_url( $url ) {
	$parts = parse_url( trim( (string) $url ) );
	if ( ! is_array( $parts ) || empty( $parts['scheme'] ) || empty( $parts['host'] ) || isset( $parts['user'] ) || isset( $parts['pass'] )
		|| isset( $parts['query'] ) || isset( $parts['fragment'] ) || ( isset( $parts['path'] ) && '' !== trim( $parts['path'], '/' ) ) ) {
		return '';
	}
	$scheme = strtolower( $parts['scheme'] );
	$host   = strtolower( $parts['host'] );
	$local  = in_array( $host, array( 'localhost', '127.0.0.1', '::1', '[::1]' ), true );
	if ( 'https' !== $scheme && ! ( 'http' === $scheme && $local ) ) {
		return '';
	}
	return $scheme . '://' . $host . ( isset( $parts['port'] ) ? ':' . (int) $parts['port'] : '' );
}

/** İşlem seviyesine göre WooCommerce REST izni: iade talebi siparişe not yazdığı için okuma/yazma ister. */
function helpnest_rest_permission_for_level( $level ) {
	return 'return_request' === $level ? 'read_write' : 'read';
}

/** Vekilin kabul ettiği panel yolu: küçük harf, rakam, tire, alt çizgi ve eğik çizgi; '..' yok. */
function helpnest_valid_proxy_path( $path ) {
	return is_string( $path ) && 1 === preg_match( '#^[A-Za-z0-9_\-/]{1,200}$#', $path ) && false === strpos( $path, '..' ) && false === strpos( $path, '//' );
}
