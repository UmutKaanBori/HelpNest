<?php
/**
 * HelpNest sunucusuna imzalı sunucu-sunucu istekleri. Site gizli anahtarı yalnızca imza için kullanılır, gönderilmez.
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

class HelpNest_Client {
	/**
	 * İmzalı istek. $path: /api/site/v1/... Dönüş: array( 'status' => int, 'body' => mixed, 'raw' => string ) ya da WP_Error.
	 *
	 * @param string $method  HTTP yöntemi.
	 * @param string $path    Yol ve isteğe bağlı sorgu.
	 * @param mixed  $body    Dizi (JSON'a çevrilir), ham dizge ya da null.
	 * @param string $content_type Ham gövdenin içerik türü.
	 */
	public static function signed( $method, $path, $body = null, $content_type = 'application/json' ) {
		$settings = HelpNest_Settings::get();
		$secrets  = HelpNest_Settings::secrets();
		if ( ! HelpNest_Settings::is_connected() ) {
			return new WP_Error( 'helpnest_not_connected', __( 'HelpNest bağlantısı yok.', 'helpnest' ) );
		}
		$raw = '';
		if ( is_array( $body ) ) {
			$raw = wp_json_encode( $body );
		} elseif ( is_string( $body ) ) {
			$raw = $body;
		}
		$timestamp = time();
		$nonce     = bin2hex( random_bytes( 16 ) );
		$headers   = array(
			'X-HN-Site'      => (string) (int) $settings['site_id'],
			'X-HN-Timestamp' => (string) $timestamp,
			'X-HN-Nonce'     => $nonce,
			'X-HN-Signature' => helpnest_request_signature( $secrets['site_secret'], $method, $path, $timestamp, $nonce, $raw ),
		);
		if ( '' !== $raw ) {
			$headers['Content-Type'] = $content_type;
		}
		return self::send( $method, $settings['server_url'] . $path, $headers, $raw );
	}

	/** İmzasız istek (yalnızca kod değişimi için). */
	public static function post_json( $url, array $body ) {
		return self::send( 'POST', $url, array( 'Content-Type' => 'application/json' ), wp_json_encode( $body ) );
	}

	private static function send( $method, $url, array $headers, $raw ) {
		$response = wp_remote_request(
			$url,
			array(
				'method'      => $method,
				'headers'     => $headers,
				'body'        => '' === $raw ? null : $raw,
				'timeout'     => 20,
				'redirection' => 0,
			)
		);
		if ( is_wp_error( $response ) ) {
			return $response;
		}
		$text = wp_remote_retrieve_body( $response );
		return array(
			'status' => (int) wp_remote_retrieve_response_code( $response ),
			'body'   => json_decode( $text, true ),
			'raw'    => $text,
			'type'   => (string) wp_remote_retrieve_header( $response, 'content-type' ),
		);
	}
}
