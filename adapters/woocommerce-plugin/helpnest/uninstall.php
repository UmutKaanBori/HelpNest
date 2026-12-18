<?php
/**
 * Eklenti silinince: HelpNest seçenekleri ve gizli anahtarlar silinir, üretilen WooCommerce REST anahtarı iptal edilir.
 * HelpNest sunucusundaki kayıtlar için önce "Bağlantıyı kes" kullanılmalıdır.
 *
 * @package HelpNest
 */

if ( ! defined( 'WP_UNINSTALL_PLUGIN' ) ) {
	exit;
}
$helpnest_settings = get_option( 'helpnest_settings', array() );
if ( is_array( $helpnest_settings ) && ! empty( $helpnest_settings['rest_key_id'] ) ) {
	global $wpdb;
	$wpdb->delete( $wpdb->prefix . 'woocommerce_api_keys', array( 'key_id' => (int) $helpnest_settings['rest_key_id'] ), array( '%d' ) ); // phpcs:ignore WordPress.DB.DirectDatabaseQuery.DirectQuery
}
if ( is_array( $helpnest_settings ) && ! empty( $helpnest_settings['webhook_id'] ) && class_exists( 'WC_Webhook' ) ) {
	$helpnest_webhook = new WC_Webhook( (int) $helpnest_settings['webhook_id'] );
	if ( $helpnest_webhook->get_id() ) {
		$helpnest_webhook->delete( true );
	}
}
foreach ( array( 'helpnest_settings', 'helpnest_secrets', 'helpnest_migrated_from_connector', 'helpnest_rewrite_version', 'helpnest_last_learn' ) as $helpnest_option ) {
	delete_option( $helpnest_option );
}
