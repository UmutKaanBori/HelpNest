<?php
/**
 * Plugin Name:          HelpNest
 * Plugin URI:           https://github.com/ahmeteminisin38/helpnest
 * Description:          WooCommerce mağazanız için Türkçe müşteri destek asistanı: ürün ve sipariş soruları, fotoğraflı iade talebi, temsilciye aktarım.
 * Version:              1.1.1
 * Requires at least:    6.4
 * Requires PHP:         7.4
 * Author:               HelpNest
 * License:              GPL-2.0-or-later
 * License URI:          https://www.gnu.org/licenses/gpl-2.0.html
 * Text Domain:          helpnest
 * Domain Path:          /languages
 * WC requires at least: 8.0
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

define( 'HELPNEST_VERSION', '1.1.1' );
define( 'HELPNEST_FILE', __FILE__ );
define( 'HELPNEST_DIR', plugin_dir_path( __FILE__ ) );
define( 'HELPNEST_URL', plugin_dir_url( __FILE__ ) );

require_once HELPNEST_DIR . 'includes/functions.php';
require_once HELPNEST_DIR . 'includes/class-helpnest-settings.php';
require_once HELPNEST_DIR . 'includes/class-helpnest-client.php';
require_once HELPNEST_DIR . 'includes/class-helpnest-connect.php';
require_once HELPNEST_DIR . 'includes/class-helpnest-rest.php';
require_once HELPNEST_DIR . 'includes/class-helpnest-storefront.php';
require_once HELPNEST_DIR . 'includes/class-helpnest-account.php';
require_once HELPNEST_DIR . 'includes/class-helpnest-learn.php';
require_once HELPNEST_DIR . 'admin/class-helpnest-admin.php';

// HPOS (yüksek performanslı sipariş tabloları) uyumluluğu: eklenti siparişlere yalnızca WooCommerce API'leriyle erişir.
add_action(
	'before_woocommerce_init',
	function () {
		if ( class_exists( '\Automattic\WooCommerce\Utilities\FeaturesUtil' ) ) {
			\Automattic\WooCommerce\Utilities\FeaturesUtil::declare_compatibility( 'custom_order_tables', HELPNEST_FILE, true );
		}
	}
);

register_activation_hook( HELPNEST_FILE, array( 'HelpNest_Settings', 'activate' ) );

add_action(
	'plugins_loaded',
	function () {
		load_plugin_textdomain( 'helpnest', false, dirname( plugin_basename( HELPNEST_FILE ) ) . '/languages' );
		HelpNest_Settings::maybe_migrate();
		HelpNest_Connect::init();
		HelpNest_Rest::init();
		HelpNest_Admin::init();
		HelpNest_Learn::init();
		// Vitrin ve müşteri anahtarı yalnızca WooCommerce etkinken; yoksa yönetici uyarısı gösterilir, eklenti çökmez.
		if ( class_exists( 'WooCommerce' ) ) {
			HelpNest_Storefront::init();
			HelpNest_Account::init();
		}
	}
);
