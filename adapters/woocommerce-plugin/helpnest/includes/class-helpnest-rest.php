<?php
/**
 * WordPress REST vekili (/wp-json/helpnest/v1/...). Yetki (manage_woocommerce) ve wp_rest nonce WordPress tarafından denetlenir;
 * istek site gizli anahtarıyla imzalanıp HelpNest'e iletilir. Tarayıcı HelpNest'e doğrudan bağlanmaz.
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

class HelpNest_Rest {
	const NS = 'helpnest/v1';

	public static function init() {
		add_action( 'rest_api_init', array( __CLASS__, 'routes' ) );
	}

	public static function can_manage() {
		return current_user_can( 'manage_woocommerce' );
	}

	public static function routes() {
		register_rest_route( self::NS, '/status', array( 'methods' => 'GET', 'callback' => array( __CLASS__, 'status' ), 'permission_callback' => array( __CLASS__, 'can_manage' ) ) );
		register_rest_route( self::NS, '/sso', array( 'methods' => 'POST', 'callback' => array( __CLASS__, 'sso' ), 'permission_callback' => array( __CLASS__, 'can_manage' ) ) );
		register_rest_route( self::NS, '/policy-pdf', array( 'methods' => 'POST', 'callback' => array( __CLASS__, 'policy_pdf' ), 'permission_callback' => array( __CLASS__, 'can_manage' ) ) );
		register_rest_route(
			self::NS,
			'/return-photo/(?P<id>\d+)/(?P<n>[1-3])',
			array( 'methods' => 'GET', 'callback' => array( __CLASS__, 'return_photo' ), 'permission_callback' => array( __CLASS__, 'can_manage' ) )
		);
		register_rest_route(
			self::NS,
			'/panel/(?P<path>[A-Za-z0-9_\-/]+)',
			array(
				'methods'             => array( 'GET', 'POST', 'PUT' ),
				'callback'            => array( __CLASS__, 'panel' ),
				'permission_callback' => array( __CLASS__, 'can_manage' ),
			)
		);
	}

	private static function respond( $result ) {
		if ( is_wp_error( $result ) ) {
			return new WP_REST_Response( array( 'detail' => $result->get_error_message() ), 502 );
		}
		$body = is_array( $result['body'] ) ? $result['body'] : array( 'detail' => wp_strip_all_tags( substr( $result['raw'], 0, 300 ) ) );
		return new WP_REST_Response( $body, $result['status'] );
	}

	/** Bağlantı durumu; widget anahtarı politika PDF'i sonrası açıldıysa yerel ayar ve webhook güncellenir. */
	public static function status() {
		if ( ! HelpNest_Settings::is_connected() ) {
			return new WP_REST_Response( array( 'connected' => false ), 200 );
		}
		$r = HelpNest_Client::signed( 'GET', '/api/site/v1/status' );
		if ( ! is_wp_error( $r ) && 200 === $r['status'] && is_array( $r['body'] ) ) {
			HelpNest_Settings::update(
				array(
					'widget_key'   => sanitize_text_field( (string) $r['body']['widget_key'] ),
					'store_name'   => sanitize_text_field( (string) $r['body']['store_name'] ),
					'action_level' => sanitize_key( (string) $r['body']['action_level'] ),
				)
			);
			HelpNest_Connect::ensure_webhook();
		}
		return self::respond( $r );
	}

	public static function sso() {
		return self::respond( HelpNest_Client::signed( 'POST', '/api/site/v1/sso', array() ) );
	}

	/** İzin listesi HelpNest tarafında da denetlenir; burada yalnızca yol biçimi doğrulanır. */
	public static function panel( WP_REST_Request $request ) {
		$path = (string) $request['path'];
		if ( ! helpnest_valid_proxy_path( $path ) ) {
			return new WP_REST_Response( array( 'detail' => 'Geçersiz yol.' ), 400 );
		}
		$query = array();
		foreach ( array( 'status', 'q', 'from', 'to', 'limit', 't', 'sample', 'month' ) as $key ) {
			$value = $request->get_param( $key );
			if ( null !== $value && '' !== $value && is_scalar( $value ) ) {
				$query[ $key ] = sanitize_text_field( (string) $value );
			}
		}
		$target = '/api/site/v1/proxy/' . ltrim( $path, '/' ) . ( $query ? '?' . http_build_query( $query, '', '&', PHP_QUERY_RFC3986 ) : '' );
		$method = $request->get_method();
		$body   = 'GET' === $method ? null : $request->get_body();
		return self::respond( HelpNest_Client::signed( $method, $target, $body ) );
	}

	/** İade fotoğrafını HelpNest'ten alıp görüntü olarak döndürür; belirteç 5 dakika geçerli, HelpNest'te doğrulanır. */
	public static function return_photo( WP_REST_Request $request ) {
		$token = sanitize_text_field( (string) $request->get_param( 't' ) );
		$r     = HelpNest_Client::signed( 'GET', '/api/site/v1/proxy/api/woo-returns/' . (int) $request['id'] . '/photos/' . (int) $request['n'] . '?' . http_build_query( array( 't' => $token ), '', '&', PHP_QUERY_RFC3986 ) );
		if ( is_wp_error( $r ) || 200 !== $r['status'] || 0 !== strpos( $r['type'], 'image/' ) ) {
			return new WP_REST_Response( array( 'detail' => __( 'Fotoğraf alınamadı.', 'helpnest' ) ), 404 );
		}
		add_filter(
			'rest_pre_serve_request',
			function () use ( $r ) {
				header( 'Content-Type: image/jpeg' );
				header( 'Cache-Control: private, no-store' );
				header( 'X-Content-Type-Options: nosniff' );
				echo $r['raw']; // phpcs:ignore WordPress.Security.EscapeOutput.OutputNotEscaped -- ikili görüntü verisi
				return true;
			}
		);
		return new WP_REST_Response( null, 200 );
	}

	/** Politika PDF'i: WordPress'e yüklenen dosya çok parçalı gövdeyle HelpNest'e iletilir (en fazla 10 MB). */
	public static function policy_pdf( WP_REST_Request $request ) {
		$files = $request->get_file_params();
		if ( empty( $files['file']['tmp_name'] ) || ! is_uploaded_file( $files['file']['tmp_name'] ) || $files['file']['size'] > 10 * MB_IN_BYTES ) {
			return new WP_REST_Response( array( 'detail' => __( 'En fazla 10 MB bir PDF seçin.', 'helpnest' ) ), 400 );
		}
		$content  = file_get_contents( $files['file']['tmp_name'] ); // phpcs:ignore WordPress.WP.AlternativeFunctions.file_get_contents_file_get_contents
		if ( 0 !== strpos( $content, '%PDF' ) ) {
			return new WP_REST_Response( array( 'detail' => __( 'Dosya PDF değil.', 'helpnest' ) ), 400 );
		}
		$boundary = 'hn' . bin2hex( random_bytes( 12 ) );
		$name     = sanitize_file_name( $files['file']['name'] );
		$body     = "--{$boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{$name}\"\r\nContent-Type: application/pdf\r\n\r\n" . $content . "\r\n--{$boundary}--\r\n";
		return self::respond( HelpNest_Client::signed( 'POST', '/api/site/v1/proxy/api/policies/pdf', $body, 'multipart/form-data; boundary=' . $boundary ) );
	}
}
