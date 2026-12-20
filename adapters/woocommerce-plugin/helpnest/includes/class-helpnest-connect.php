<?php
/**
 * Tek tıkla bağlanma: HelpNest'te onay → tek kullanımlık kod → sunucudan sunucuya değişim → REST anahtarı ve webhook.
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

class HelpNest_Connect {
	const STATE_TRANSIENT = 'helpnest_connect_state_';

	public static function init() {
		add_action( 'admin_post_helpnest_connect', array( __CLASS__, 'start' ) );
		add_action( 'admin_post_helpnest_disconnect', array( __CLASS__, 'disconnect' ) );
		add_action( 'admin_init', array( __CLASS__, 'maybe_callback' ) );
		add_filter( 'http_allowed_safe_ports', array( __CLASS__, 'allow_server_port' ), 10, 2 );
	}

	/** Sipariş webhook'u HelpNest'in portuna (ör. 5095) teslim edilebilsin; bkz. helpnest_allowed_safe_ports. */
	public static function allow_server_port( $ports, $host = '' ) {
		return helpnest_allowed_safe_ports( $ports, $host, HelpNest_Settings::get()['server_url'] );
	}

	private static function require_cap() {
		if ( ! current_user_can( 'manage_woocommerce' ) ) {
			wp_die( esc_html__( 'Bu işlem için yetkiniz yok.', 'helpnest' ), 403 );
		}
	}

	public static function admin_page_url( $args = array() ) {
		return add_query_arg( array_merge( array( 'page' => 'helpnest' ), $args ), admin_url( 'admin.php' ) );
	}

	/** 1. adım: HelpNest onay sayfasına yönlendir. state, kullanıcıya bağlı 10 dakikalık geçici değerde tutulur. */
	public static function start() {
		self::require_cap();
		check_admin_referer( 'helpnest_connect' );
		$server = helpnest_normalize_server_url( isset( $_POST['server_url'] ) ? sanitize_text_field( wp_unslash( $_POST['server_url'] ) ) : '' );
		$level  = isset( $_POST['action_level'] ) ? sanitize_key( wp_unslash( $_POST['action_level'] ) ) : 'catalog_only';
		if ( ! in_array( $level, array( 'catalog_only', 'order_read', 'return_request' ), true ) ) {
			$level = 'catalog_only';
		}
		if ( '' === $server ) {
			wp_safe_redirect( self::admin_page_url( array( 'helpnest_notice' => 'bad_url' ) ) );
			exit;
		}
		HelpNest_Settings::update( array( 'server_url' => $server, 'action_level' => $level ) );
		$state = bin2hex( random_bytes( 24 ) );
		set_transient( self::STATE_TRANSIENT . get_current_user_id(), $state, 10 * MINUTE_IN_SECONDS );
		$target = add_query_arg(
			array(
				'site'   => rawurlencode( untrailingslashit( site_url() ) ),
				'return' => rawurlencode( self::admin_page_url() ),
				'state'  => $state,
				'level'  => $level,
			),
			$server . '/baglan/woocommerce'
		);
		// Dış adrese yönlendirme: adres kullanıcının kaydettiği, doğrulanmış HelpNest sunucusudur.
		wp_redirect( esc_url_raw( $target ) ); // phpcs:ignore WordPress.Security.SafeRedirect.wp_redirect_wp_redirect
		exit;
	}

	/** 2. adım: HelpNest'ten dönüş. state eşleşmezse kod kullanılmaz. */
	public static function maybe_callback() {
		if ( ! isset( $_GET['page'], $_GET['hn_code'], $_GET['state'] ) || 'helpnest' !== $_GET['page'] ) {
			return;
		}
		self::require_cap();
		$state    = sanitize_text_field( wp_unslash( $_GET['state'] ) );
		$code     = sanitize_text_field( wp_unslash( $_GET['hn_code'] ) );
		$expected = get_transient( self::STATE_TRANSIENT . get_current_user_id() );
		delete_transient( self::STATE_TRANSIENT . get_current_user_id() );
		if ( ! is_string( $expected ) || '' === $expected || ! hash_equals( $expected, $state ) ) {
			wp_safe_redirect( self::admin_page_url( array( 'helpnest_notice' => 'bad_state' ) ) );
			exit;
		}
		$result = self::exchange( $code );
		wp_safe_redirect( self::admin_page_url( array( 'helpnest_notice' => is_wp_error( $result ) ? 'connect_failed' : 'connected' ) ) );
		exit;
	}

	private static function exchange( $code ) {
		$settings = HelpNest_Settings::get();
		$response = HelpNest_Client::post_json( $settings['server_url'] . '/api/connect/exchange', array( 'code' => $code, 'site_url' => untrailingslashit( site_url() ) ) );
		if ( is_wp_error( $response ) || 200 !== $response['status'] || ! is_array( $response['body'] ) || empty( $response['body']['site_secret'] ) ) {
			set_transient( 'helpnest_last_error', is_wp_error( $response ) ? $response->get_error_message() : wp_strip_all_tags( (string) ( $response['body']['detail'] ?? 'HTTP ' . $response['status'] ) ), 600 );
			return new WP_Error( 'helpnest_exchange_failed', 'exchange' );
		}
		$b = $response['body'];
		HelpNest_Settings::save_secrets(
			array(
				'site_secret'    => sanitize_text_field( $b['site_secret'] ),
				'link_secret'    => sanitize_text_field( $b['link_secret'] ),
				'webhook_secret' => sanitize_text_field( $b['webhook_secret'] ),
			)
		);
		HelpNest_Settings::update(
			array(
				'site_id'      => (int) $b['site_id'],
				'widget_key'   => sanitize_text_field( (string) $b['widget_key'] ),
				'store_name'   => sanitize_text_field( (string) $b['store_name'] ),
				'action_level' => sanitize_key( (string) $b['action_level'] ),
				'connected_at' => gmdate( 'c' ),
			)
		);
		self::create_rest_key( sanitize_key( (string) $b['action_level'] ) );
		self::create_webhook();
		return true;
	}

/**
 * WooCommerce REST anahtarını eklenti üretir (WC_Auth::create_keys ile aynı tablo ve özet). wc-auth uç noktası geri çağırma
 * adresinde HTTPS istediği için yerel geliştirmede kullanılamıyor; bkz. docs/wordpress-gelistirme.md.
 */
private static function create_rest_key( $level ) {
global $wpdb;
if ( ! function_exists( 'wc_rand_hash' ) || ! function_exists( 'wc_api_hash' ) ) {
return;
}
self::revoke_rest_key();
$consumer_key    = 'ck_' . wc_rand_hash();
$consumer_secret = 'cs_' . wc_rand_hash();
$wpdb->insert( // phpcs:ignore WordPress.DB.DirectDatabaseQuery.DirectQuery
$wpdb->prefix . 'woocommerce_api_keys',
array(
'user_id'         => get_current_user_id(),
'description'     => 'HelpNest (' . $level . ')',
'permissions'     => helpnest_rest_permission_for_level( $level ),
'consumer_key'    => wc_api_hash( $consumer_key ),
'consumer_secret' => $consumer_secret,
'truncated_key'   => substr( $consumer_key, -7 ),
),
array( '%d', '%s', '%s', '%s', '%s', '%s' )
);
$key_id = (int) $wpdb->insert_id;
HelpNest_Settings::update( array( 'rest_key_id' => $key_id ) );
$sent = HelpNest_Client::signed( 'POST', '/api/site/v1/rest-key', array( 'consumer_key' => $consumer_key, 'consumer_secret' => $consumer_secret ) );
if ( is_wp_error( $sent ) || 200 !== $sent['status'] ) {
set_transient( 'helpnest_last_error', __( 'REST anahtarı HelpNest\'e iletilemedi.', 'helpnest' ), 600 );
}
}

private static function revoke_rest_key() {
global $wpdb;
$key_id = (int) HelpNest_Settings::get()['rest_key_id'];
if ( $key_id > 0 ) {
$wpdb->delete( $wpdb->prefix . 'woocommerce_api_keys', array( 'key_id' => $key_id ), array( '%d' ) ); // phpcs:ignore WordPress.DB.DirectDatabaseQuery.DirectQuery
}
}

/** Sipariş güncellendi webhook'u: teslimat adresi HelpNest, gizli anahtar bağlantıda alınan webhook anahtarı. */
private static function create_webhook() {
if ( ! class_exists( 'WC_Webhook' ) ) {
return;
}
self::delete_webhook();
$settings = HelpNest_Settings::get();
$secrets  = HelpNest_Settings::secrets();
if ( '' === $settings['widget_key'] ) {
return; // Widget anahtarı politika PDF'i yüklenince açılır; webhook o zaman Kurulum ekranından yeniden kurulur.
}
$webhook = new WC_Webhook();
$webhook->set_name( 'HelpNest sipariş durumu' );
$webhook->set_user_id( get_current_user_id() );
$webhook->set_topic( 'order.updated' );
$webhook->set_secret( $secrets['webhook_secret'] );
$webhook->set_delivery_url( $settings['server_url'] . '/api/integrations/woocommerce/webhook?key=' . rawurlencode( $settings['widget_key'] ) );
$webhook->set_status( 'active' );
$webhook->save();
HelpNest_Settings::update( array( 'webhook_id' => (int) $webhook->get_id() ) );
}

public static function ensure_webhook() {
if ( ! HelpNest_Settings::is_connected() ) {
return;
}
$id = (int) HelpNest_Settings::get()['webhook_id'];
if ( $id > 0 && class_exists( 'WC_Webhook' ) ) {
$webhook = new WC_Webhook( $id );
if ( $webhook->get_id() && 'disabled' === $webhook->get_status() ) {
// Eski sürümde port engeli yüzünden devre dışı kalmış webhook yeniden açılır (sayaç sıfırlanır).
$webhook->set_failure_count( 0 );
$webhook->set_status( 'active' );
$webhook->save();
}
}
if ( 0 === $id ) {
self::create_webhook();
}
}

private static function delete_webhook() {
$id = (int) HelpNest_Settings::get()['webhook_id'];
if ( $id > 0 && class_exists( 'WC_Webhook' ) ) {
$webhook = new WC_Webhook( $id );
if ( $webhook->get_id() ) {
$webhook->delete( true );
}
}
}

/** Bağlantıyı kes: HelpNest'e bildir, REST anahtarını iptal et, webhook'u ve yerel gizli anahtarları sil. */
public static function disconnect() {
self::require_cap();
check_admin_referer( 'helpnest_disconnect' );
if ( HelpNest_Settings::is_connected() ) {
HelpNest_Client::signed( 'POST', '/api/site/v1/disconnect', array() );
}
self::revoke_rest_key();
self::delete_webhook();
HelpNest_Settings::clear_connection();
wp_safe_redirect( self::admin_page_url( array( 'helpnest_notice' => 'disconnected' ) ) );
exit;
}
}