<?php
/**
 * Plugin Name: HelpNest demo – Manavınız mağaza deneyimi
 * Description: baslat.bat ile açılan eski "Manavınız" mağazasının müşteri deneyimini demo WooCommerce sitesine taşır:
 *              demo bakiye ile ödeme (yeni hesaba 1.000 TL), iptal ve iadede tutarın bakiyeye dönmesi, üst barda bakiye,
 *              "Gram hesabı yapmıyoruz. Biri çürükse, hepsi bizden!" reklam bandı ve 3 adımlı alışveriş şeridi.
 *              Gerçek para hareketi yoktur; bakiye yalnızca kullanıcı meta verisinde tutulan sanal tutardır. Sunum internetsiz
 *              yapıldığı için dış kaynak (yazı tipi, betik, görsel) yüklenmez.
 *              tools/wp-dev/wp-kur.php demo-manav adımı bu dosyayı wp-content/mu-plugins klasörüne kopyalar. Yalnızca demo içindir.
 *
 * @package HelpNest
 */

defined( 'ABSPATH' ) || exit;

const HELPNEST_DEMO_BAKIYE_META      = '_helpnest_demo_bakiye';
const HELPNEST_DEMO_BAKIYE_BASLANGIC = '1000.00';
const HELPNEST_DEMO_BAKIYE_GATEWAY   = 'helpnest_bakiye';

// ---------- Bakiye ----------

/** Kullanıcının demo bakiyesi (TL, 2 basamak). İlk okunduğunda başlangıç bakiyesi tanımlanır; böylece eski demo hesapları da 1.000 TL ile başlar. */
function helpnest_demo_bakiye( $user_id ) {
	$user_id = (int) $user_id;
	if ( $user_id <= 0 ) {
		return 0.0;
	}
	$value = get_user_meta( $user_id, HELPNEST_DEMO_BAKIYE_META, true );
	if ( '' === $value ) {
		update_user_meta( $user_id, HELPNEST_DEMO_BAKIYE_META, HELPNEST_DEMO_BAKIYE_BASLANGIC );
		$value = HELPNEST_DEMO_BAKIYE_BASLANGIC;
	}
	return round( (float) $value, 2 );
}

/** Bakiyeye tutar ekler (eksi tutar düşer) ve yeni bakiyeyi döndürür. */
function helpnest_demo_bakiye_ekle( $user_id, $amount ) {
	$new = round( helpnest_demo_bakiye( $user_id ) + (float) $amount, 2 );
	update_user_meta( (int) $user_id, HELPNEST_DEMO_BAKIYE_META, number_format( $new, 2, '.', '' ) );
	return $new;
}

function helpnest_demo_bakiye_html( $amount ) {
	return function_exists( 'wc_price' ) ? wc_price( $amount ) : esc_html( number_format( (float) $amount, 2, ',', '.' ) . ' TL' );
}

add_action( 'user_register', 'helpnest_demo_bakiye' );

// ---------- Ödeme yöntemi: Demo bakiye ----------

add_action( 'plugins_loaded', function () {
	if ( ! class_exists( 'WC_Payment_Gateway' ) || class_exists( 'HelpNest_Demo_Bakiye_Gateway' ) ) {
		return;
	}

	class HelpNest_Demo_Bakiye_Gateway extends WC_Payment_Gateway {
		public function __construct() {
			$this->id                 = HELPNEST_DEMO_BAKIYE_GATEWAY;
			$this->method_title       = 'Demo bakiye';
			$this->method_description = 'Tutar müşterinin demo bakiyesinden düşer. Gerçek para hareketi yoktur.';
			$this->has_fields         = false;
			$this->supports           = array( 'products', 'refunds' );
			$this->init_form_fields();
			$this->init_settings();
			$this->enabled     = $this->get_option( 'enabled', 'yes' );
			$this->title       = $this->get_option( 'title', 'Demo bakiye' );
			$this->description = $this->get_option( 'description', 'Tutar bakiyenizden düşer. Yeni hesaplara deneme için 1.000 TL bakiye tanımlanır.' );
			add_action( 'woocommerce_update_options_payment_gateways_' . $this->id, array( $this, 'process_admin_options' ) );
		}

		public function init_form_fields() {
			$this->form_fields = array(
				'enabled'     => array( 'title' => 'Etkin', 'type' => 'checkbox', 'label' => 'Demo bakiye ile ödemeyi aç', 'default' => 'yes' ),
				'title'       => array( 'title' => 'Başlık', 'type' => 'text', 'default' => 'Demo bakiye' ),
				'description' => array( 'title' => 'Açıklama', 'type' => 'textarea', 'default' => 'Tutar bakiyenizden düşer. Yeni hesaplara deneme için 1.000 TL bakiye tanımlanır.' ),
			);
		}

		/** Yalnızca giriş yapmış müşteriye ve bakiye sepete yetiyorsa gösterilir. */
		public function is_available() {
			if ( ! parent::is_available() || ! is_user_logged_in() ) {
				return false;
			}
			$total = ( function_exists( 'WC' ) && WC()->cart ) ? (float) WC()->cart->get_total( 'edit' ) : 0.0;
			return helpnest_demo_bakiye( get_current_user_id() ) + 0.0001 >= $total;
		}

		public function get_description() {
			$text = parent::get_description();
			if ( is_user_logged_in() ) {
				$text .= ' Güncel bakiyeniz: ' . wp_strip_all_tags( helpnest_demo_bakiye_html( helpnest_demo_bakiye( get_current_user_id() ) ) ) . '.';
			}
			return $text;
		}

		public function process_payment( $order_id ) {
			$order   = wc_get_order( $order_id );
			$user_id = (int) $order->get_customer_id();
			$total   = round( (float) $order->get_total(), 2 );
			if ( $user_id <= 0 || $user_id !== get_current_user_id() ) {
				wc_add_notice( 'Demo bakiye ile ödemek için giriş yapın.', 'error' );
				return array( 'result' => 'failure' );
			}
			if ( helpnest_demo_bakiye( $user_id ) + 0.0001 < $total ) {
				wc_add_notice( 'Bakiyeniz bu sipariş için yetersiz.', 'error' );
				return array( 'result' => 'failure' );
			}
			$left = helpnest_demo_bakiye_ekle( $user_id, -$total );
			$order->update_meta_data( '_helpnest_bakiye_odenen', number_format( $total, 2, '.', '' ) );
			$order->add_order_note( sprintf( 'Demo bakiyeden %s düşüldü. Kalan bakiye: %s.', wp_strip_all_tags( wc_price( $total ) ), wp_strip_all_tags( wc_price( $left ) ) ) );
			$order->payment_complete();
			WC()->cart->empty_cart();
			return array( 'result' => 'success', 'redirect' => $this->get_return_url( $order ) );
		}

		/** WooCommerce iade ekranında "Demo bakiye ile iade et" düğmesi: tutar müşterinin bakiyesine döner. */
		public function process_refund( $order_id, $amount = null, $reason = '' ) {
			$order = wc_get_order( $order_id );
			if ( ! $order || ! $order->get_customer_id() || null === $amount || (float) $amount <= 0 ) {
				return new WP_Error( 'helpnest_bakiye', 'İade tutarı veya müşteri bulunamadı.' );
			}
			$left = helpnest_demo_bakiye_ekle( $order->get_customer_id(), (float) $amount );
			$order->add_order_note( sprintf( 'İade: %s demo bakiyeye eklendi. Yeni bakiye: %s.%s', wp_strip_all_tags( wc_price( $amount ) ), wp_strip_all_tags( wc_price( $left ) ), $reason ? ' Sebep: ' . $reason : '' ) );
			return true;
		}
	}

	add_filter( 'woocommerce_payment_gateways', function ( $gateways ) {
		$gateways[] = 'HelpNest_Demo_Bakiye_Gateway';
		return $gateways;
	} );
}, 20 );

/**
 * Sipariş iptalinde (müşteri sohbetten, mağaza sahibi panelden) ödenen tutarın henüz iade edilmemiş kısmı bakiyeye döner.
 * Bir sipariş için yalnızca bir kez çalışır.
 */
add_action( 'woocommerce_order_status_cancelled', function ( $order_id, $order = null ) {
	$order = $order instanceof WC_Order ? $order : wc_get_order( $order_id );
	if ( ! $order || HELPNEST_DEMO_BAKIYE_GATEWAY !== $order->get_payment_method() || '' === (string) $order->get_meta( '_helpnest_bakiye_odenen' ) || $order->get_meta( '_helpnest_bakiye_iptal_iadesi' ) ) {
		return;
	}
	$amount = round( (float) $order->get_meta( '_helpnest_bakiye_odenen' ) - (float) $order->get_total_refunded(), 2 );
	if ( $amount <= 0 ) {
		return;
	}
	$left = helpnest_demo_bakiye_ekle( $order->get_customer_id(), $amount );
	$order->update_meta_data( '_helpnest_bakiye_iptal_iadesi', number_format( $amount, 2, '.', '' ) );
	$order->add_order_note( sprintf( 'Sipariş iptal edildi: %s demo bakiyeye geri yüklendi. Yeni bakiye: %s.', wp_strip_all_tags( wc_price( $amount ) ), wp_strip_all_tags( wc_price( $left ) ) ) );
	$order->save();
}, 10, 2 );

/**
 * Mağaza sahibinin HelpNest iade ekranından elle onayladığı iade: eklenti WooCommerce'te para hareketi olmadan iade kaydı açar
 * (gerçek mağazada parayı sahibi öder). Demo bakiyeyle ödenmiş siparişte bu tutar müşterinin bakiyesine eklenir; kayıt başına bir kez.
 */
add_action( 'woocommerce_refund_created', function ( $refund_id, $args ) {
	if ( ! empty( $args['refund_payment'] ) || false === strpos( (string) ( $args['reason'] ?? '' ), 'HelpNest iade talebi #' ) ) {
		return;
	}
	$refund = wc_get_order( $refund_id );
	$order  = $refund ? wc_get_order( $refund->get_parent_id() ) : false;
	if ( ! $order || HELPNEST_DEMO_BAKIYE_GATEWAY !== $order->get_payment_method() || ! $order->get_customer_id() || $refund->get_meta( '_helpnest_bakiye_eklendi' ) ) {
		return;
	}
	$amount = round( (float) $refund->get_amount(), 2 );
	if ( $amount <= 0 ) {
		return;
	}
	$left = helpnest_demo_bakiye_ekle( $order->get_customer_id(), $amount );
	$refund->update_meta_data( '_helpnest_bakiye_eklendi', '1' );
	$refund->save();
	$order->add_order_note( sprintf( 'Elle onaylanan iade: %s demo bakiyeye eklendi. Yeni bakiye: %s.', wp_strip_all_tags( wc_price( $amount ) ), wp_strip_all_tags( wc_price( $left ) ) ) );
}, 10, 2 );

/**
 * Yapay zekânın onayladığı iade: HelpNest siparişe "talep:kalem:miktar" yazar (REST, mağaza anahtarıyla), tutarı burası hesaplar ve demo bakiyeye
 * iade eder. Yalnızca demo bakiyeyle ödenmiş siparişlerde, talep başına bir kez çalışır; başka ödeme yöntemlerinde iadeyi mağaza sahibi yapar.
 */
add_action( 'woocommerce_rest_insert_shop_order_object', function ( $order, $request ) {
	$mark = '';
	foreach ( (array) $request->get_param( 'meta_data' ) as $m ) {
		if ( is_array( $m ) && '_helpnest_auto_return' === ( $m['key'] ?? '' ) ) { $mark = (string) ( $m['value'] ?? '' ); }
	}
	if ( ! preg_match( '/^(\d+):(\d+):(\d+)$/', $mark, $p ) || HELPNEST_DEMO_BAKIYE_GATEWAY !== $order->get_payment_method() ) {
		return;
	}
	$done = '_helpnest_auto_return_done_' . $p[1];
	$item = $order->get_item( (int) $p[2] );
	if ( ! $item instanceof WC_Order_Item_Product || $order->get_meta( $done ) ) {
		return;
	}
	// Mağaza kuralı: bir ürünün tek parçası bile çürük çıkarsa o ürünün siparişteki tamamı iade edilir (gram hesabı yok);
	// siparişteki diğer ürünler iade edilmez. Daha önce iade edilen kısım düşülür.
	$qty    = $item->get_quantity() - absint( $order->get_qty_refunded_for_item( $item->get_id() ) );
	$amount = round( (float) $item->get_total() - (float) $order->get_total_refunded_for_item( $item->get_id() ), 2 );
	if ( $qty < 1 || $amount <= 0 ) {
		return;
	}
	$order->update_meta_data( $done, '1' );
	$order->save();
	$refund = wc_create_refund( array(
		'order_id'       => $order->get_id(),
		'amount'         => $amount,
		'reason'         => 'Yapay zekâ onaylı iade (talep ' . $p[1] . ')',
		'line_items'     => array( $item->get_id() => array( 'qty' => $qty, 'refund_total' => $amount ) ),
		'refund_payment' => true,
		'restock_items'  => false, // bozuk ürün stoğa dönmez
	) );
	if ( is_wp_error( $refund ) ) {
		$order->delete_meta_data( $done );
		$order->save();
		$order->add_order_note( 'Otomatik iade yapılamadı: ' . $refund->get_error_message() );
	}
}, 10, 2 );

/**
 * Sohbetten sipariş: HelpNest müşterinin onayından sonra siparişi REST ile "beklemede" açar ve "_helpnest_sohbet_siparisi" ile işaretler.
 * Tutar burada WooCommerce fiyatlarıyla hesaplanır ve demo bakiyeden düşülür; bakiye yetmezse sipariş "başarısız" olur. Bir kez çalışır.
 */
add_action( 'woocommerce_rest_insert_shop_order_object', function ( $order, $request, $creating = false ) {
	$mark = '';
	foreach ( (array) $request->get_param( 'meta_data' ) as $m ) {
		if ( is_array( $m ) && '_helpnest_sohbet_siparisi' === ( $m['key'] ?? '' ) ) { $mark = (string) ( $m['value'] ?? '' ); }
	}
	if ( ! $creating || '' === $mark || HELPNEST_DEMO_BAKIYE_GATEWAY !== $order->get_payment_method() || ! $order->get_customer_id()
		|| '' !== (string) $order->get_meta( '_helpnest_bakiye_odenen' ) || ! $order->has_status( 'pending' ) ) {
		return;
	}
	$order->calculate_totals( false );
	$total   = round( (float) $order->get_total(), 2 );
	$user_id = (int) $order->get_customer_id();
	if ( $total <= 0 ) {
		return;
	}
	if ( helpnest_demo_bakiye( $user_id ) + 0.0001 < $total ) {
		$order->update_status( 'failed', 'Sohbetten sipariş: demo bakiye yetersiz.' );
		return;
	}
	$left = helpnest_demo_bakiye_ekle( $user_id, -$total );
	$order->update_meta_data( '_helpnest_bakiye_odenen', number_format( $total, 2, '.', '' ) );
	$order->add_order_note( sprintf( 'Sohbetten sipariş (HelpNest, müşteri onaylı): demo bakiyeden %s düşüldü. Kalan bakiye: %s.', wp_strip_all_tags( wc_price( $total ) ), wp_strip_all_tags( wc_price( $left ) ) ) );
	$order->save();
	$order->payment_complete(); // "hazırlanıyor" durumu ve stok düşümü
}, 10, 3 );

// İade formu: çürük/ezik talebinde miktar sorulmaz, ürünün siparişteki miktarının tamamı talep edilir (HelpNest eklentisi
// formu template_redirect'te işler; bu kanca ondan önce çalışır). Sipariş oturumdaki müşterinin değilse dokunulmaz.
add_action( 'template_redirect', function () {
	if ( empty( $_POST['helpnest_return'] ) || ! in_array( $_POST['reason'] ?? '', array( 'curuk', 'ezik' ), true ) ) { // phpcs:ignore WordPress.Security.NonceVerification.Missing
		return;
	}
	$parts = explode( ':', sanitize_text_field( wp_unslash( $_POST['line'] ?? '' ) ) ); // phpcs:ignore WordPress.Security.NonceVerification.Missing
	$order = 2 === count( $parts ) ? wc_get_order( (int) $parts[0] ) : false;
	$item  = $order ? $order->get_item( (int) $parts[1] ) : false;
	if ( $order && $item instanceof WC_Order_Item_Product && (int) $order->get_customer_id() === get_current_user_id() ) {
		$_POST['quantity'] = (string) $item->get_quantity();
	}
}, 1 );
add_action( 'woocommerce_account_iade-taleplerim_endpoint', function () {
	?>
	<p class="hn-iade-kural" id="hn-iade-kural">Bir parçası bile çürük ya da ezik çıkan ürünün <strong>siparişteki tamamı</strong> iade edilir; miktar girmenize gerek yok.</p>
	<script>
	document.addEventListener("DOMContentLoaded",function(){var r=document.getElementById("hn-reason"),q=document.getElementById("hn-qty"),n=document.getElementById("hn-iade-kural");if(!r||!q)return;var box=q.closest("p");
	var rb=r.closest("p");function t(){var tam=r.value==="curuk"||r.value==="ezik";if(box)box.style.display=tam?"none":"";if(rb){rb.classList.toggle("form-row-wide",tam);rb.classList.toggle("form-row-last",!tam);}if(n)n.style.display=tam?"":"none";}r.addEventListener("change",t);t();});
	</script>
	<?php
}, 5 );

// Sepet ve ödeme blokları: ödeme yöntemi derleme adımı olmadan, düz JavaScript ile kaydedilir.
add_action( 'woocommerce_blocks_payment_method_type_registration', function ( $registry ) {
	if ( ! class_exists( 'Automattic\WooCommerce\Blocks\Payments\Integrations\AbstractPaymentMethodType' ) || class_exists( 'HelpNest_Demo_Bakiye_Blocks' ) ) {
		return;
	}

	final class HelpNest_Demo_Bakiye_Blocks extends Automattic\WooCommerce\Blocks\Payments\Integrations\AbstractPaymentMethodType {
		protected $name = HELPNEST_DEMO_BAKIYE_GATEWAY;

		public function initialize() {
			$this->settings = get_option( 'woocommerce_' . HELPNEST_DEMO_BAKIYE_GATEWAY . '_settings', array() );
		}

		public function is_active() {
			return 'no' !== ( $this->settings['enabled'] ?? 'yes' );
		}

		public function get_payment_method_script_handles() {
			$handle = 'helpnest-demo-bakiye-blocks';
			if ( ! wp_script_is( $handle, 'registered' ) ) {
				wp_register_script( $handle, false, array( 'wc-blocks-registry', 'wc-settings', 'wp-element' ), '1.0', true );
				wp_add_inline_script( $handle, <<<'JS'
( function () {
	var s = window.wc.wcSettings.getSetting( 'helpnest_bakiye_data', {} );
	var el = window.wp.element.createElement;
	var content = function () { return el( 'p', null, s.description ); };
	window.wc.wcBlocksRegistry.registerPaymentMethod( {
		name: 'helpnest_bakiye',
		label: el( 'span', null, s.title ),
		ariaLabel: s.title,
		content: el( content ),
		edit: el( content ),
		supports: { features: s.supports || [ 'products' ] },
		canMakePayment: function ( arg ) {
			if ( ! s.loggedIn ) { return false; }
			var total = arg && arg.cartTotals ? parseInt( arg.cartTotals.total_price, 10 ) : 0;
			return s.balanceMinor >= total;
		}
	} );
} )();
JS
				);
			}
			return array( $handle );
		}

		public function get_payment_method_data() {
			$uid      = get_current_user_id();
			$balance  = helpnest_demo_bakiye( $uid );
			$decimals = function_exists( 'wc_get_price_decimals' ) ? wc_get_price_decimals() : 2;
			$desc     = $this->settings['description'] ?? 'Tutar bakiyenizden düşer. Yeni hesaplara deneme için 1.000 TL bakiye tanımlanır.';
			if ( $uid ) {
				$desc .= ' Güncel bakiyeniz: ' . html_entity_decode( wp_strip_all_tags( helpnest_demo_bakiye_html( $balance ) ), ENT_QUOTES | ENT_HTML5, 'UTF-8' ) . '.';
			}
			return array(
				'title'        => $this->settings['title'] ?? 'Demo bakiye',
				'description'  => $desc,
				'supports'     => array( 'products' ),
				'loggedIn'     => (bool) $uid,
				'balanceMinor' => (int) round( $balance * pow( 10, $decimals ) ),
			);
		}
	}

	$registry->register( new HelpNest_Demo_Bakiye_Blocks() );
} );

// Manavınız'daki kural: 250 TL üstü kargo ücretsiz. Ücretsiz kargo uygunsa ücretli seçenek gösterilmez.
add_filter( 'woocommerce_package_rates', function ( $rates ) {
	$free = array_filter( $rates, function ( $rate ) { return 'free_shipping' === $rate->get_method_id(); } );
	return $free ? $free : $rates;
}, 100 );

// ---------- Bakiyenin görünmesi ----------

/** Üst bardaki hesap simgesinin yanında bakiye (Manavınız'daki "Bakiye: … TL" rozeti). */
add_filter( 'render_block_woocommerce/customer-account', function ( $html ) {
	if ( ! is_user_logged_in() ) {
		return $html;
	}
	return $html . '<a class="hn-bakiye-rozet" href="' . esc_url( wc_get_page_permalink( 'myaccount' ) ) . '">Bakiye: ' . helpnest_demo_bakiye_html( helpnest_demo_bakiye( get_current_user_id() ) ) . '</a>';
} );

add_action( 'woocommerce_account_dashboard', function () {
	echo '<p class="hn-bakiye-ozet">Demo bakiyeniz: <strong>' . helpnest_demo_bakiye_html( helpnest_demo_bakiye( get_current_user_id() ) ) . '</strong>. Siparişler bu bakiyeden ödenir; iptal ve onaylanan iadelerde tutar bakiyenize geri yüklenir.</p>';
} );

add_action( 'woocommerce_register_form', function () {
	echo '<p class="hn-bakiye-not">Yeni hesaplara deneme için 1.000 TL bakiye tanımlanır.</p>';
} );

// ---------- E-postasız kayıt (demo) ----------
// Sunum internetsiz yapıldığı için e-posta gönderilemez: kayıt formunda yalnızca kullanıcı adı ve şifre istenir. WooCommerce e-posta
// alanını zorunlu tuttuğu için boş bırakılırsa kullanıcı adından demo adresi (kullanici@musteri.manav.local) üretilir.
add_action( 'wp_loaded', function () {
	if ( empty( $_POST['register'] ) || ! empty( $_POST['email'] ) ) { // phpcs:ignore WordPress.Security.NonceVerification
		return;
	}
	$user = isset( $_POST['username'] ) ? sanitize_user( wp_unslash( $_POST['username'] ), true ) : ''; // phpcs:ignore WordPress.Security.NonceVerification
	if ( '' !== $user ) {
		$_POST['email'] = strtolower( $user ) . '@musteri.manav.local';
	}
}, 5 );
// Demo: kayıtta basit şifreler (ör. musteri123) kabul edilir; WooCommerce'in şifre gücü ölçeri kapatılır.
add_filter( 'woocommerce_min_password_strength', function () { return 0; } );
add_action( 'wp_enqueue_scripts', function () { wp_dequeue_script( 'wc-password-strength-meter' ); }, 100 );

// Demo adreslerine (.local) e-posta gönderilmez; çevrimdışı sunumda wp_mail beklemesin.
add_filter( 'pre_wp_mail', function ( $return, $atts ) {
	$to = implode( ',', (array) ( $atts['to'] ?? array() ) );
	return ( '' !== $to && preg_match( '/@[a-z0-9.-]+\.local\b/i', $to ) ) ? false : $return;
}, 10, 2 );
add_action( 'woocommerce_register_form_start', function () {
	echo '<style>.woocommerce-form-register p:has(#reg_email){display:none}</style>';
	echo '<script>document.addEventListener("DOMContentLoaded",function(){var e=document.getElementById("reg_email");if(e){e.required=false;e.removeAttribute("aria-required");}});</script>';
} );

// ---------- Reklam bandı ve adım şeridi (Manavınız ana sayfası) ----------

function helpnest_demo_manav_bant() {
	$iade = function_exists( 'wc_get_account_endpoint_url' ) ? wc_get_account_endpoint_url( 'iade-taleplerim' ) : home_url( '/' );
	ob_start();
	?>
	<div class="hn-manav">
		<div class="promo-banner" role="region" aria-label="Tazelik garantisi">
			<span class="promo-badge">TAZELİK GARANTİSİ</span>
			<h2 class="promo-headline">Gram hesabı yapmıyoruz. Biri çürükse, hepsi bizden!</h2>
			<p class="promo-sub">Fotoğrafını yükleyin, yapay zekâ incelesin, tutar dakikalar içinde bakiyenize dönsün.</p>
			<div class="promo-bottom">
				<ul class="promo-chips">
					<li>250 TL üzeri <strong>kargo bedava</strong></li>
					<li>Yeni üyelere <strong>HOSGELDIN25</strong></li>
				</ul>
				<a href="<?php echo esc_url( $iade ); ?>" class="promo-cta">Fotoğrafla iade →</a>
			</div>
		</div>
		<ol class="steps-strip">
			<li><b>1</b><span><strong>Ürünü seçin</strong>Miktarı kilo olarak ayarlayıp sepete ekleyin.</span></li>
			<li><b>2</b><span><strong>Siparişi onaylayın</strong>Tutar bakiyenizden düşer, kargo onayda hesaplanır.</span></li>
			<li><b>3</b><span><strong>Sorun mu var?</strong>Bozuk gelen ürünü <a href="<?php echo esc_url( $iade ); ?>">fotoğrafla iade edin</a>.</span></li>
		</ol>
	</div>
	<?php
	return ob_get_clean();
}

function helpnest_demo_manav_bant_sayfasi() {
	return function_exists( 'is_shop' ) && ( is_shop() || is_front_page() ) && ! is_paged();
}

// Blok tema (Twenty Twenty-Five): bant ürün listesinin hemen üstüne, sayfada bir kez eklenir.
add_filter( 'render_block', function ( $html, $block ) {
	static $done = false;
	if ( $done || ! in_array( $block['blockName'] ?? '', array( 'woocommerce/product-collection', 'woocommerce/legacy-template' ), true ) || ! helpnest_demo_manav_bant_sayfasi() ) {
		return $html;
	}
	$done = true;
	return helpnest_demo_manav_bant() . $html;
}, 10, 2 );

add_action( 'wp_head', function () {
	?>
	<style id="helpnest-demo-manav">
	.hn-manav{margin:0 auto 22px;max-width:var(--wp--style--global--wide-size,1340px)}
	.hn-manav .promo-banner{display:grid;gap:12px;padding:30px 32px;margin-bottom:16px;border-radius:20px;background:radial-gradient(circle at 88% 18%,rgba(255,214,68,.3),transparent 42%),linear-gradient(125deg,#0d3523 0%,#15633c 55%,#1f8a4c 100%);color:#fff;border:2px solid #f5c542;box-shadow:0 14px 34px rgba(13,53,35,.24)}
	.hn-manav .promo-badge{justify-self:start;background:#ffd447;color:#142d1f;font-size:.8rem;font-weight:900;letter-spacing:.1em;padding:6px 13px;border-radius:999px}
	.hn-manav .promo-headline{margin:0;font-size:clamp(2rem,5vw,3.6rem);line-height:1.04;font-weight:900;letter-spacing:-.025em;color:#fff;text-shadow:0 4px 18px rgba(0,0,0,.28)}
	.hn-manav .promo-sub{margin:0;font-size:clamp(1rem,1.6vw,1.15rem);color:#e5f7ec}
	.hn-manav .promo-bottom{display:flex;align-items:center;justify-content:space-between;gap:12px 20px;flex-wrap:wrap}
	.hn-manav .promo-chips{display:flex;gap:8px 18px;flex-wrap:wrap;margin:0;padding:0;list-style:none;font-size:.95rem;color:#e5f7ec}
	.hn-manav .promo-chips li::before{content:"✓ ";color:#ffd447;font-weight:800}
	.hn-manav .promo-chips strong{color:#ffd447}
	.hn-manav .promo-cta{white-space:nowrap;padding:12px 22px;background:#ffd447;color:#142d1f;text-decoration:none;font-weight:800;border-radius:12px}
	.hn-manav .promo-cta:hover{background:#ffc400}
	@media(max-width:600px){.hn-manav .promo-banner{padding:20px}.hn-manav .promo-cta{width:100%;text-align:center}}
	.hn-manav .steps-strip{list-style:none;margin:0;padding:0;display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:12px}
	.hn-manav .steps-strip li{display:flex;gap:12px;align-items:flex-start;padding:14px 16px;background:#fff;border:1px solid #e4e1d8;border-radius:14px}
	.hn-manav .steps-strip b{flex-shrink:0;width:28px;height:28px;border-radius:50%;display:grid;place-items:center;background:#e3f3e8;color:#15633c;font-size:.9rem}
	.hn-manav .steps-strip span{font-size:.88rem;color:#6b6b63}
	.hn-manav .steps-strip strong{display:block;color:#1d1d1b;font-size:.95rem;font-weight:600}
	@media(min-width:600px) and (max-width:1439px){header .wp-block-navigation{font-size:.88rem;--wp--style--block-gap:.85em;gap:.85em}header .wp-block-navigation .wp-block-navigation-item__content{white-space:nowrap}header .wp-block-site-title{white-space:nowrap;font-size:1.05rem}}
	footer.wp-block-template-part .wp-block-navigation{display:none}
	body.woocommerce-shop .wp-block-query-title,body.woocommerce-shop .woocommerce-products-header__title{display:none}
	.hn-bakiye-rozet{margin-left:6px;padding:3px 8px;border-radius:999px;background:#e3f3e8;color:#15633c;font-size:.78rem;font-weight:600;text-decoration:none;white-space:nowrap}
	.hn-bakiye-not{font-size:.9rem;color:#15633c}
	@media(max-width:760px){.hn-manav .steps-strip{grid-template-columns:1fr}}
	</style>
	<?php
} );

// HelpNest eklentisi elle onaylanan iadede "parayı siz ödersiniz" der (gerçek mağaza için doğru). Demo bakiyeyle ödenen siparişte tutar
// kendiliğinden bakiyeye geçtiği için (woocommerce_refund_created kancası) yönetim ekranındaki yazılar buna göre değiştirilir.
add_filter( 'gettext_helpnest', function ( $t ) {
	return str_replace( 'para otomatik gönderilmez, ödemeyi siz yaparsınız.', 'demo bakiyeyle ödenen siparişte tutar müşterinin bakiyesine kendiliğinden eklenir.', $t );
} );
add_action( 'admin_footer', function () {
	?>
	<script>
	(function(){var p=[["Para otomatik gönderilmez ve stok değişmez; müşteriye ödemeyi siz yaparsınız.","Stok değişmez; demo bakiyeyle ödenen siparişte tutar müşterinin bakiyesine kendiliğinden eklenir."],["Para iadesini müşteriye siz yapın.","Demo bakiyeyle ödenen siparişte tutar müşterinin bakiyesine eklendi."]];
	function fix(){var w=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT),n;while((n=w.nextNode())){var v=n.nodeValue,o=v;p.forEach(function(x){if(v.indexOf(x[0])>=0)v=v.split(x[0]).join(x[1]);});if(v!==o)n.nodeValue=v;}}
	fix();new MutationObserver(fix).observe(document.body,{childList:true,subtree:true});})();
	</script>
	<?php
} );

// "Siteyi öğren" yalnızca mağaza sayfalarını (kargo, iade, SSS, iletişim…) ve ürünleri öğrenir; blog yazıları (tarifler, duyurular)
// müşteri sorularına cevap vermediği için alınmaz.
add_filter( 'helpnest_learn_skip', function ( $skip, $post ) {
	return $skip || ( $post instanceof WP_Post && 'post' === $post->post_type );
}, 10, 2 );

