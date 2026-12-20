<?php
/**
 * Vitrin: widget betiği (gecikmeli) ve oturum açmış müşteri için imzalı, 10 dakikalık tek kullanımlık anahtar.
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

class HelpNest_Storefront {
	const TOKEN_TTL = 600;

	public static function init() {
		add_action( 'wp_enqueue_scripts', array( __CLASS__, 'enqueue' ) );
		add_action( 'rest_api_init', array( __CLASS__, 'routes' ) );
		// Asistanın satış katkısı: sohbetten sepete eklenen ürünün görüşme kimliği siparişe yazılır (klasik ve blok ödeme sayfası).
		add_action( 'woocommerce_checkout_create_order', array( __CLASS__, 'tag_order' ), 10, 1 );
		add_action( 'woocommerce_store_api_checkout_update_order_from_request', array( __CLASS__, 'tag_order_store_api' ), 10, 1 );
	}

	const TICKET_COOKIE = 'helpnest_tickets';

	/** Çerezdeki görüşme kimlikleri (biçimi doğrulanmış). */
	public static function cookie_tickets() {
		$raw = isset( $_COOKIE[ self::TICKET_COOKIE ] ) ? sanitize_text_field( wp_unslash( $_COOKIE[ self::TICKET_COOKIE ] ) ) : '';
		return helpnest_merge_tickets( $raw, '' );
	}

	private static function set_ticket_cookie( $value, $expires ) {
		if ( headers_sent() ) {
			return;
		}
		setcookie(
			self::TICKET_COOKIE,
			$value,
			array(
				'expires'  => $expires,
				'path'     => COOKIEPATH ? COOKIEPATH : '/',
				'domain'   => COOKIE_DOMAIN,
				'secure'   => is_ssl(),
				'httponly' => true,
				'samesite' => 'Lax',
			)
		);
	}

	/**
	 * Siparişe "_helpnest_tickets" yazar ve çerezi temizler. Para, fiyat ya da kalem değişmez; yalnızca katkı ölçümü içindir.
	 *
	 * @param WC_Order $order Sipariş.
	 */
	public static function tag_order( $order ) {
		$tickets = self::cookie_tickets();
		if ( '' === $tickets || ! $order instanceof WC_Order ) {
			return false;
		}
		$order->update_meta_data( '_helpnest_tickets', helpnest_merge_tickets( (string) $order->get_meta( '_helpnest_tickets' ) . ',' . $tickets, '' ) );
		self::set_ticket_cookie( '', time() - HOUR_IN_SECONDS );
		return true;
	}

	/** Blok ödeme sayfası (Store API): meta ayrıca kaydedilir. */
	public static function tag_order_store_api( $order ) {
		if ( self::tag_order( $order ) ) {
			$order->save_meta_data();
		}
	}

	/** Widget yalnızca bağlantı kuruluysa, widget anahtarı açıldıysa ve sahip "mağazada göster"i açtıysa yüklenir. */
	public static function should_load() {
		$s = HelpNest_Settings::get();
		return HelpNest_Settings::is_connected() && ! empty( $s['enabled'] ) && 1 === preg_match( '/^HN-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{4}$/', $s['widget_key'] );
	}

	public static function enqueue() {
		if ( ! self::should_load() ) {
			return;
		}
		$s   = HelpNest_Settings::get();
		$src = $s['server_url'] . '/widget.js?key=' . rawurlencode( $s['widget_key'] );
		wp_enqueue_script( 'helpnest-widget', esc_url_raw( $src ), array(), null, array( 'in_footer' => true, 'strategy' => 'defer' ) );
		// Prompt 06: sohbetten sepete ekleme. Betik yalnızca HelpNest çerçevesinden (köken + kaynak pencere) gelen imzalı belirteci kabul eder.
		if ( class_exists( 'WooCommerce' ) ) {
			wp_enqueue_script( 'helpnest-cart', HELPNEST_URL . 'assets/helpnest-cart.js', array(), HELPNEST_VERSION, array( 'in_footer' => true, 'strategy' => 'defer' ) );
			wp_localize_script(
				'helpnest-cart',
				'HelpNestCart',
				array(
					'origin'     => untrailingslashit( $s['server_url'] ),
					'verify'     => esc_url_raw( rest_url( 'helpnest/v1/cart-verify' ) ),
					'tokenUrl'   => esc_url_raw( rest_url( 'helpnest/v1/customer-token' ) ),
					'restNonce'  => wp_create_nonce( 'wp_rest' ),
					'storeApi'   => esc_url_raw( rest_url( 'wc/store/v1/cart/add-item' ) ),
					'storeNonce' => wp_create_nonce( 'wc_store_api' ),
				)
			);
		}
		$token = self::customer_token( $s['widget_key'] );
		if ( '' !== $token ) {
			wp_add_inline_script( 'helpnest-widget', 'window.HelpNestCustomer = ' . wp_json_encode( array( 'token' => $token ) ) . ';', 'before' );
		}
	}

	public static function routes() {
		register_rest_route(
			'helpnest/v1',
			'/cart-verify',
			array(
				'methods'             => 'POST',
				'callback'            => array( __CLASS__, 'cart_verify' ),
				'permission_callback' => '__return_true', // misafir de sepete ekleyebilir; yetki imzalı belirteçten gelir
			)
		);
		register_rest_route(
			'helpnest/v1',
			'/customer-token',
			array(
				'methods'             => 'GET',
				'callback'            => array( __CLASS__, 'customer_token_endpoint' ),
				'permission_callback' => '__return_true',
			)
		);
	}
	/** Oturum açmış müşteri için taze widget anahtarı döndürür (misafirde boş). */
	public static function customer_token_endpoint() {
		$s = HelpNest_Settings::get();
		if ( ! self::should_load() ) {
			return new WP_REST_Response( array( 'token' => '' ), 200 );
		}
		return new WP_REST_Response( array( 'token' => self::customer_token( $s['widget_key'] ) ), 200 );
	}
	/**
	 * Belirteci doğrular (imza, süre, tek kullanım) ve ürünün satılabilir olduğunu denetler. Sepete ekleme tarayıcıda Store API ile yapılır;
	 * fiyatı WooCommerce kendi kaydından hesaplar.
	 *
	 * @param WP_REST_Request $request İstek.
	 */
	public static function cart_verify( WP_REST_Request $request ) {
		$token = (string) $request->get_param( 'token' );
		$r     = helpnest_verify_cart_token( HelpNest_Settings::secrets()['link_secret'], $token, time() );
		if ( ! is_array( $r ) ) {
			return new WP_REST_Response( array( 'detail' => 'Sepet belirteci geçersiz: ' . $r ), 403 );
		}
		$used = 'helpnest_cart_' . $r['n'];
		if ( get_transient( $used ) ) {
			return new WP_REST_Response( array( 'detail' => 'Sepet belirteci geçersiz: tekrar kullanıldı' ), 403 );
		}
		set_transient( $used, 1, max( 60, $r['x'] - time() + 60 ) );
		$product = wc_get_product( $r['p'] );
		if ( $r['s'] && 0 === $r['q'] && $product ) {
			// Sohbet sepetinden çıkarılan ürün: satılabilirlik denetimi gerekmez, tarayıcı mağaza sepetinden çıkarır.
			return new WP_REST_Response( array( 'id' => $product->get_id(), 'quantity' => 0, 'set' => true, 'name' => wp_strip_all_tags( $product->get_name() ) ), 200 );
		}
		if ( ! $product || 'publish' !== $product->get_status() || ! $product->is_purchasable() || ! $product->is_in_stock() ) {
			return new WP_REST_Response( array( 'detail' => 'Ürün şu an satın alınamıyor.' ), 409 );
		}
		if ( '' !== $r['t'] ) {
			// Görüşme kimliği yalnızca imzalı belirteçten gelir; 7 gün saklanır (katkı penceresi), sipariş verilince silinir.
			self::set_ticket_cookie( helpnest_merge_tickets( self::cookie_tickets(), $r['t'] ), time() + 7 * DAY_IN_SECONDS );
		}
		return new WP_REST_Response( array( 'id' => $product->get_id(), 'quantity' => $r['q'], 'set' => $r['s'], 'name' => wp_strip_all_tags( $product->get_name() ) ), 200 );
	}
	/** Misafirde boş: widget anonim kalır. E-postanın kendisi değil, yalnızca SHA-256 özeti anahtara girer. */
	public static function customer_token( $widget_key ) {
		if ( ! is_user_logged_in() ) {
			return '';
		}
		$secret = HelpNest_Settings::secrets()['link_secret'];
		$user   = wp_get_current_user();
		if ( '' === $secret || ! $user || ! $user->exists() || '' === $user->user_email ) {
			return '';
		}
		return helpnest_customer_token( $secret, $widget_key, $user->ID, $user->user_email, time() + self::TOKEN_TTL, bin2hex( random_bytes( 16 ) ) );
	}
}
