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
			'/return-refund/(?P<id>\d{1,12})',
			array( 'methods' => 'POST', 'callback' => array( __CLASS__, 'return_refund' ), 'permission_callback' => array( __CLASS__, 'can_manage' ) )
		);
		register_rest_route(
			self::NS,
			'/panel/(?P<path>[A-Za-z0-9_\-/]+)',
			array(
				'methods'             => array( 'GET', 'POST', 'PUT', 'DELETE' ),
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

	/**
	 * Onaylanan iade talebi için WooCommerce'te iade kaydı oluşturur. Para hareketi yoktur (refund_payment=false): ödeme ağ geçidi çağrılmaz,
	 * müşteriye ödemeyi mağaza kendi yapar. Stok değişmez. Tutar HelpNest'teki talepten gelir ve kalemin iade edilmemiş kısmıyla sınırlanır.
	 * Aynı talep için ikinci kayıt açılmaz. Kayıt "woocommerce_order_refunded" kancasını tetikler; HelpNest talebi "iade edildi" yapar.
	 *
	 * @param WP_REST_Request $request İstek.
	 */
	public static function return_refund( WP_REST_Request $request ) {
		$id = (int) $request['id'];
		if ( ! function_exists( 'wc_create_refund' ) ) {
			return new WP_REST_Response( array( 'detail' => __( 'WooCommerce etkin değil.', 'helpnest' ) ), 409 );
		}
		$r = HelpNest_Client::signed( 'GET', '/api/site/v1/proxy/api/woo-returns/' . $id );
		if ( is_wp_error( $r ) || 200 !== $r['status'] || ! is_array( $r['body'] ) ) {
			return self::respond( $r );
		}
		$ret = $r['body'];
		if ( 'onaylandi' !== (string) $ret['status'] ) {
			return new WP_REST_Response( array( 'detail' => __( 'Yalnızca onaylanmış iade talebi için iade kaydı oluşturulur.', 'helpnest' ) ), 409 );
		}
		$order = wc_get_order( (int) $ret['orderId'] );
		if ( ! $order || 'shop_order' !== $order->get_type() ) {
			return new WP_REST_Response( array( 'detail' => __( 'Sipariş bulunamadı.', 'helpnest' ) ), 404 );
		}
		$meta_key = '_helpnest_refund_' . $id;
		$existing = (int) $order->get_meta( $meta_key );
		if ( $existing > 0 ) {
			return new WP_REST_Response( array( 'ok' => true, 'refundId' => $existing, 'already' => true ), 200 );
		}
		$lock = 'helpnest_refund_lock_' . $id;
		if ( get_transient( $lock ) ) {
			return new WP_REST_Response( array( 'detail' => __( 'Bu talep için iade kaydı zaten oluşturuluyor.', 'helpnest' ) ), 409 );
		}
		set_transient( $lock, 1, 60 );
		$item_id = (int) $ret['lineId'];
		$item    = $order->get_item( $item_id );
		if ( ! $item || ! $item instanceof WC_Order_Item_Product ) {
			return new WP_REST_Response( array( 'detail' => __( 'Sipariş kalemi bulunamadı.', 'helpnest' ) ), 404 );
		}
		$taxes      = $item->get_taxes();
		$tax_rates  = isset( $taxes['total'] ) && is_array( $taxes['total'] ) ? $taxes['total'] : array();
		$line_gross = (float) $item->get_total() + (float) $item->get_total_tax();
		$amount_k   = helpnest_refund_amount_kurus( (int) $ret['lineTotalKurus'], (int) round( $line_gross * 100 ), (int) round( (float) $order->get_total_refunded_for_item( $item_id ) * 100 ) );
		$amount_k   = min( $amount_k, (int) round( (float) $order->get_remaining_refund_amount() * 100 ) );
		if ( $amount_k <= 0 ) {
			return new WP_REST_Response( array( 'detail' => __( 'Bu kalem için iade edilecek tutar kalmadı.', 'helpnest' ) ), 409 );
		}
		$amount  = $amount_k / 100;
		$ratio   = $line_gross > 0 ? $amount / $line_gross : 0;
		$tax_out = array();
		foreach ( $tax_rates as $rate_id => $tax ) {
			$tax_out[ $rate_id ] = wc_format_decimal( (float) $tax * $ratio, wc_get_price_decimals() );
		}
		$qty_left = (int) $item->get_quantity() - absint( $order->get_qty_refunded_for_item( $item_id ) );
		$qty      = max( 0, min( (int) $ret['quantity'], $qty_left ) );
		$refund   = wc_create_refund(
			array(
				'amount'         => wc_format_decimal( $amount, wc_get_price_decimals() ),
				/* translators: %d: HelpNest iade talebi numarası */
				'reason'         => sprintf( __( 'HelpNest iade talebi #%d onaylandı (para hareketi eklenti tarafından yapılmadı).', 'helpnest' ), $id ),
				'order_id'       => $order->get_id(),
				'line_items'     => array(
					$item_id => array(
						'qty'          => $qty,
						'refund_total' => wc_format_decimal( $amount - array_sum( array_map( 'floatval', $tax_out ) ), wc_get_price_decimals() ),
						'refund_tax'   => $tax_out,
					),
				),
				'refund_payment' => false,
				'restock_items'  => false,
			)
		);
		if ( is_wp_error( $refund ) ) {
			return new WP_REST_Response( array( 'detail' => $refund->get_error_message() ), 409 );
		}
		$order = wc_get_order( $order->get_id() );
		$order->update_meta_data( $meta_key, (string) $refund->get_id() );
		$order->save_meta_data();
		return new WP_REST_Response( array( 'ok' => true, 'refundId' => $refund->get_id(), 'amountKurus' => $amount_k ), 200 );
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
