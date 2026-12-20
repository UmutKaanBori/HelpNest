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

/**
 * Prompt 06: HelpNest'in imzaladığı sepet belirteci. Biçim: c1.{base64url(json)}.{hex(HMAC-SHA256(link_secret, "cart|" + gövde))}.
 * İçerik: p ürün kimliği, q miktar, t görüşme, x son kullanma, n nonce. Fiyat taşınmaz. Dönüş: array( p, q, n, x ) ya da hata dizgesi.
 *
 * @param string $secret Bağlantı gizli anahtarı.
 * @param string $token  Belirteç.
 * @param int    $now    Şimdiki zaman (unix).
 */
function helpnest_verify_cart_token( $secret, $token, $now ) {
	if ( '' === (string) $secret || ! is_string( $token ) || ! preg_match( '/^c1\.([A-Za-z0-9_-]{10,600})\.([0-9a-f]{64})$/', $token, $m ) ) {
		return 'biçim';
	}
	$expected = hash_hmac( 'sha256', 'cart|c1.' . $m[1], (string) $secret );
	if ( ! hash_equals( $expected, $m[2] ) ) {
		return 'imza';
	}
	$json = json_decode( (string) base64_decode( strtr( $m[1], '-_', '+/' ) ), true );
	if ( ! is_array( $json ) || ! isset( $json['p'], $json['q'], $json['x'], $json['n'] ) ) {
		return 'biçim';
	}
	if ( (int) $json['x'] < (int) $now ) {
		return 'süresi dolmuş';
	}
	$q   = (int) $json['q'];
	$set = isset( $json['s'] ) && 1 === (int) $json['s']; // sohbet sepeti eşitlemesi: q hedef miktar, 0 = sepetten çıkar
	if ( (int) $json['p'] <= 0 || $q < ( $set ? 0 : 1 ) || $q > 50 || ! preg_match( '/^[0-9a-f]{16,64}$/', (string) $json['n'] ) ) {
		return 'biçim';
	}
	$t = isset( $json['t'] ) && is_string( $json['t'] ) && preg_match( '/^[A-Za-z0-9_-]{16,64}$/', $json['t'] ) ? $json['t'] : '';
	return array( 'p' => (int) $json['p'], 'q' => $q, 'n' => (string) $json['n'], 'x' => (int) $json['x'], 't' => $t, 's' => $set );
}

/**
 * Sohbet görüşme kimlikleri listesine yenisini ekler (virgülle ayrılmış, en fazla 10, biçimi geçersiz olanlar atılır).
 * Siparişe "_helpnest_tickets" olarak yazılır; HelpNest satış özetinde asistanın katkısını bu kimliklerle eşleştirir (misafir sipariş dahil).
 *
 * @param string $list   Mevcut liste.
 * @param string $ticket Eklenecek kimlik.
 */
function helpnest_merge_tickets( $list, $ticket ) {
	$out = array();
	foreach ( array_merge( explode( ',', (string) $list ), array( (string) $ticket ) ) as $t ) {
		$t = trim( $t );
		if ( '' !== $t && preg_match( '/^[A-Za-z0-9_-]{16,64}$/', $t ) && ! in_array( $t, $out, true ) ) {
			$out[] = $t;
		}
	}
	return implode( ',', array_slice( $out, -10 ) );
}

/**
 * İade kaydı tutarı (kuruş): HelpNest'teki talep tutarı, kalemin henüz iade edilmemiş kısmıyla sınırlanır.
 *
 * @param int $requested_kurus Talep tutarı (kuruş).
 * @param int $line_total_kurus Kalemin sipariş tutarı (kuruş).
 * @param int $already_kurus    Bu kalem için daha önce iade edilen tutar (kuruş, pozitif).
 */
function helpnest_refund_amount_kurus( $requested_kurus, $line_total_kurus, $already_kurus ) {
	$left = max( 0, (int) $line_total_kurus - max( 0, (int) $already_kurus ) );
	return max( 0, min( (int) $requested_kurus, $left ) );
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

/**
 * WooCommerce webhook'ları wp_safe_remote_request ile gönderilir; WordPress bu yolla yalnızca 80, 443, 8080 ve sitenin
 * kendi portuna izin verir. HelpNest başka bir portta (ör. http://127.0.0.1:5095) çalışıyorsa her teslimat reddedilir ve
 * WooCommerce 5 başarısız denemeden sonra webhook'u "devre dışı" yapar. Yalnızca bağlı HelpNest sunucusunun portu eklenir.
 */
function helpnest_allowed_safe_ports( $ports, $host, $server_url ) {
	$ports  = is_array( $ports ) ? $ports : array();
	$server = parse_url( (string) $server_url );
	if ( ! is_array( $server ) || empty( $server['host'] ) || empty( $server['port'] ) ) {
		return $ports;
	}
	if ( strtolower( (string) $host ) !== strtolower( $server['host'] ) ) {
		return $ports;
	}
	$port = (int) $server['port'];
	if ( ! in_array( $port, $ports, true ) ) {
		$ports[] = $port;
	}
	return $ports;
}

