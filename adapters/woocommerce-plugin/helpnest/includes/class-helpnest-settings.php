<?php
/**
 * Ayarlar. Gizli değerler ayrı ve autoload=no seçenekte durur; sayfaya, tarayıcıya ve loglara gitmez.
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

class HelpNest_Settings {
	const OPTION  = 'helpnest_settings';
	const SECRETS = 'helpnest_secrets';
	const LEGACY  = 'helpnest_connector_settings';
	const LEGACY_SECRET = 'helpnest_connector_customer_secret';

	public static function defaults() {
		return array(
			'server_url'   => '',
			'site_id'      => 0,
			'widget_key'   => '',
			'store_name'   => '',
			'action_level' => 'catalog_only',
			'enabled'      => false,
			'connected_at' => '',
			'webhook_id'   => 0,
			'rest_key_id'  => 0,
		);
	}

	public static function get() {
		$saved = get_option( self::OPTION, array() );
		return wp_parse_args( is_array( $saved ) ? $saved : array(), self::defaults() );
	}

	public static function update( array $changes ) {
		update_option( self::OPTION, array_merge( self::get(), $changes ), true );
	}

	public static function secrets() {
		$saved = get_option( self::SECRETS, array() );
		return wp_parse_args( is_array( $saved ) ? $saved : array(), array( 'site_secret' => '', 'link_secret' => '', 'webhook_secret' => '' ) );
	}

	public static function save_secrets( array $secrets ) {
		// autoload=no: her sayfa yüklemesinde belleğe alınmaz.
		if ( false === get_option( self::SECRETS, false ) ) {
			add_option( self::SECRETS, $secrets, '', 'no' );
		} else {
			update_option( self::SECRETS, $secrets, false );
		}
	}

	public static function is_connected() {
		$s = self::get();
		$k = self::secrets();
		return (int) $s['site_id'] > 0 && '' !== $s['server_url'] && '' !== $k['site_secret'];
	}

	public static function clear_connection() {
		self::update( array( 'site_id' => 0, 'widget_key' => '', 'connected_at' => '', 'webhook_id' => 0, 'rest_key_id' => 0, 'enabled' => false ) );
		delete_option( self::SECRETS );
	}

	public static function activate() {
		self::maybe_migrate();
		// Hesabım → İade taleplerim uç noktası için kalıcı bağlantı kuralları.
		add_rewrite_endpoint( 'iade-taleplerim', EP_ROOT | EP_PAGES );
		flush_rewrite_rules();
	}

	/**
	 * 0.2.0 (helpnest-connector) ayarlarını taşır: sunucu adresi, widget anahtarı, "mağazada göster" ve müşteri bağlantı anahtarı.
	 * Site gizli anahtarı eski sürümde yoktu; bu yüzden taşınan kurulum "bağlı" sayılmaz, tek tıkla bağlanma istenir.
	 */
	public static function maybe_migrate() {
		if ( get_option( 'helpnest_migrated_from_connector' ) ) {
			return;
		}
		$legacy = get_option( self::LEGACY, null );
		if ( is_array( $legacy ) ) {
			$current = self::get();
			$url     = helpnest_normalize_server_url( isset( $legacy['base_url'] ) ? $legacy['base_url'] : '' );
			self::update(
				array(
					'server_url' => '' !== $current['server_url'] ? $current['server_url'] : $url,
					'widget_key' => '' !== $current['widget_key'] ? $current['widget_key'] : sanitize_text_field( isset( $legacy['widget_key'] ) ? $legacy['widget_key'] : '' ),
					'enabled'    => ! empty( $legacy['enabled'] ),
				)
			);
			$old_secret = (string) get_option( self::LEGACY_SECRET, '' );
			if ( '' !== $old_secret ) {
				$secrets                = self::secrets();
				$secrets['link_secret'] = $old_secret;
				self::save_secrets( $secrets );
			}
		}
		update_option( 'helpnest_migrated_from_connector', gmdate( 'c' ), false );
	}
}
