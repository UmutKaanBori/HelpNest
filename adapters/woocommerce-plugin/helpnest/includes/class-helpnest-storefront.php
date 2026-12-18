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
		$token = self::customer_token( $s['widget_key'] );
		if ( '' !== $token ) {
			wp_add_inline_script( 'helpnest-widget', 'window.HelpNestCustomer = ' . wp_json_encode( array( 'token' => $token ) ) . ';', 'before' );
		}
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
