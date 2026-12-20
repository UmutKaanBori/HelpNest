<?php
/**
 * WordPress admininde HelpNest menüsü. Ekranlar WordPress bileşenleriyle çizilir; veriler admin.js ile REST vekilinden gelir.
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

class HelpNest_Admin {
	const PAGES = array(
		'helpnest'           => 'Genel bakış',
		'helpnest-setup'     => 'Kurulum',
		'helpnest-inbox'     => 'Gelen kutusu',
		'helpnest-returns'   => 'İade talepleri',
		'helpnest-train'     => 'Asistanı eğit',
		'helpnest-insights'  => 'İçgörüler',
		'helpnest-models'    => 'Modeller',
	);

	public static function init() {
		add_action( 'admin_menu', array( __CLASS__, 'menu' ) );
		add_action( 'admin_notices', array( __CLASS__, 'notices' ) );
		add_action( 'admin_enqueue_scripts', array( __CLASS__, 'assets' ) );
		add_action( 'admin_post_helpnest_display', array( __CLASS__, 'save_display' ) );
		add_action( 'admin_bar_menu', array( __CLASS__, 'admin_bar' ), 80 );
		add_action( 'template_redirect', array( __CLASS__, 'shortcut' ) );
	}

	/** Sitenin ön yüzündeki yönetim çubuğunda HelpNest'e doğrudan bağlantı (yalnızca mağaza yöneticileri). */
	public static function admin_bar( $bar ) {
		if ( ! current_user_can( 'manage_woocommerce' ) ) {
			return;
		}
		$bar->add_node( array( 'id' => 'helpnest', 'title' => 'HelpNest', 'href' => admin_url( 'admin.php?page=helpnest' ) ) );
		foreach ( self::PAGES as $slug => $title ) {
			$bar->add_node( array( 'parent' => 'helpnest', 'id' => 'helpnest-' . $slug, 'title' => $title, 'href' => admin_url( 'admin.php?page=' . $slug ) ) );
		}
	}

	/** Sitede olmayan /helpnest adresi "Sayfa bulunamadı" yerine yönetimdeki HelpNest ekranına gider (girişsizse WordPress girişi ister). */
	public static function shortcut() {
		if ( ! is_404() || ! isset( $_SERVER['REQUEST_URI'] ) ) {
			return;
		}
		$path = trim( (string) wp_parse_url( esc_url_raw( wp_unslash( $_SERVER['REQUEST_URI'] ) ), PHP_URL_PATH ), '/' );
		$home = trim( (string) wp_parse_url( home_url( '/' ), PHP_URL_PATH ), '/' );
		if ( '' !== $home && 0 === strpos( $path, $home . '/' ) ) {
			$path = substr( $path, strlen( $home ) + 1 );
		}
		if ( 'helpnest' === strtolower( $path ) ) {
			wp_safe_redirect( admin_url( 'admin.php?page=helpnest' ) );
			exit;
		}
		// Kökte kalmış HelpNest yönetim bağlantısı (/admin.php?page=helpnest-...; '/wp-admin' sonunda '/' olmadan açılınca oluşur).
		$page = isset( $_GET['page'] ) ? sanitize_key( wp_unslash( $_GET['page'] ) ) : ''; // phpcs:ignore WordPress.Security.NonceVerification.Recommended
		if ( 'admin.php' === strtolower( $path ) && array_key_exists( $page, self::PAGES ) ) {
			wp_safe_redirect( admin_url( 'admin.php?page=' . $page ) );
			exit;
		}
	}

	public static function menu() {
		add_menu_page( 'HelpNest', 'HelpNest', 'manage_woocommerce', 'helpnest', array( __CLASS__, 'render' ), 'dashicons-format-chat', 56 );
		foreach ( self::PAGES as $slug => $title ) {
			add_submenu_page( 'helpnest', $title . ' · HelpNest', $title, 'manage_woocommerce', $slug, array( __CLASS__, 'render' ) );
		}
	}

	public static function current_page() {
		$page = isset( $_GET['page'] ) ? sanitize_key( wp_unslash( $_GET['page'] ) ) : ''; // phpcs:ignore WordPress.Security.NonceVerification.Recommended
		return array_key_exists( $page, self::PAGES ) ? $page : '';
	}

	public static function notices() {
		if ( ! current_user_can( 'manage_woocommerce' ) ) {
			return;
		}
		if ( ! class_exists( 'WooCommerce' ) ) {
			echo '<div class="notice notice-warning"><p>' . esc_html__( 'HelpNest için WooCommerce etkin olmalı. WooCommerce olmadan widget mağazada gösterilmez.', 'helpnest' ) . '</p></div>';
		}
		if ( ! function_exists( 'is_plugin_active' ) ) {
			require_once ABSPATH . 'wp-admin/includes/plugin.php';
		}
		if ( is_plugin_active( 'helpnest-connector/helpnest-connector.php' ) ) {
			echo '<div class="notice notice-warning"><p>' . esc_html__( 'Eski "HelpNest Connector" eklentisi hâlâ etkin. Ayarları HelpNest 1.0\'a taşındı; widget iki kez yüklenmesin diye eski eklentiyi devre dışı bırakın.', 'helpnest' ) . '</p></div>';
		}
		if ( '' === self::current_page() ) {
			return;
		}
		$messages = array(
			'connected'      => array( 'success', __( 'HelpNest bağlandı.', 'helpnest' ) ),
			'disconnected'   => array( 'success', __( 'Bağlantı kesildi. HelpNest anahtarları ve WooCommerce REST anahtarı silindi.', 'helpnest' ) ),
			'bad_state'      => array( 'error', __( 'Bağlantı isteği doğrulanamadı (state uyuşmadı). Yeniden deneyin.', 'helpnest' ) ),
			'bad_url'        => array( 'error', __( 'HelpNest adresi HTTPS olmalı (yerelde HTTP kabul edilir).', 'helpnest' ) ),
			'connect_failed' => array( 'error', __( 'Bağlantı tamamlanamadı: ', 'helpnest' ) . (string) get_transient( 'helpnest_last_error' ) ),
			'saved'          => array( 'success', __( 'Kaydedildi.', 'helpnest' ) ),
		);
		$key = isset( $_GET['helpnest_notice'] ) ? sanitize_key( wp_unslash( $_GET['helpnest_notice'] ) ) : ''; // phpcs:ignore WordPress.Security.NonceVerification.Recommended
		if ( isset( $messages[ $key ] ) ) {
			printf( '<div class="notice notice-%1$s is-dismissible"><p>%2$s</p></div>', esc_attr( $messages[ $key ][0] ), esc_html( $messages[ $key ][1] ) );
		}
	}

	public static function assets( $hook ) {
		if ( '' === self::current_page() ) {
			return;
		}
		wp_enqueue_style( 'helpnest-admin', HELPNEST_URL . 'admin/admin.css', array(), HELPNEST_VERSION . '-' . filemtime( __DIR__ . '/admin.css' ) );
		wp_enqueue_script( 'helpnest-admin', HELPNEST_URL . 'admin/admin.js', array( 'wp-api-fetch' ), HELPNEST_VERSION . '-' . filemtime( __DIR__ . '/admin.js' ), true ); // güncellemede tarayıcı eski betiği kullanmasın
		wp_localize_script(
			'helpnest-admin',
			'HelpNestAdmin',
			array(
				'page'       => self::current_page(),
				'connected'  => HelpNest_Settings::is_connected(),
				'orderEdit'  => self::order_edit_base(),
				'restPhoto'  => esc_url_raw( rest_url( 'helpnest/v1/return-photo/' ) ),
				'restNonce'  => wp_create_nonce( 'wp_rest' ),
			)
		);
	}

	/** Sipariş düzenleme adresi (HPOS açık/kapalı); "WooCommerce'te iadeyi yap" bağlantısı için. Sonuna sipariş kimliği eklenir. */
	private static function order_edit_base() {
		$hpos = class_exists( '\Automattic\WooCommerce\Utilities\OrderUtil' ) && \Automattic\WooCommerce\Utilities\OrderUtil::custom_orders_table_usage_is_enabled();
		return $hpos ? admin_url( 'admin.php?page=wc-orders&action=edit&id=' ) : admin_url( 'post.php?action=edit&post=' );
	}

	public static function save_display() {
		if ( ! current_user_can( 'manage_woocommerce' ) ) {
			wp_die( esc_html__( 'Bu işlem için yetkiniz yok.', 'helpnest' ), 403 );
		}
		check_admin_referer( 'helpnest_display' );
		HelpNest_Settings::update( array( 'enabled' => ! empty( $_POST['enabled'] ) ) );
		wp_safe_redirect( HelpNest_Connect::admin_page_url( array( 'page' => 'helpnest-setup', 'helpnest_notice' => 'saved' ) ) );
		exit;
	}

/** Ortak kabuk: başlık, bağlantı yoksa bağlanma kutusu, sonra sayfaya özel içerik. */
public static function render() {
if ( ! current_user_can( 'manage_woocommerce' ) ) {
wp_die( esc_html__( 'Bu sayfaya erişim izniniz yok.', 'helpnest' ) );
}
$page      = self::current_page();
$connected = HelpNest_Settings::is_connected();
echo '<div class="wrap helpnest-wrap">';
printf( '<h1 class="wp-heading-inline">%s</h1>', esc_html( self::PAGES[ $page ] ) );
if ( $connected ) {
echo ' <button type="button" class="page-title-action" id="helpnest-open-panel">' . esc_html__( 'HelpNest panelini aç', 'helpnest' ) . '</button>';
}
echo '<hr class="wp-header-end">';
if ( ! $connected && 'helpnest-setup' !== $page ) {
self::connect_box();
echo '</div>';
return;
}
switch ( $page ) {
case 'helpnest-setup':
self::page_setup();
break;
case 'helpnest-inbox':
echo '<div id="helpnest-inbox" class="helpnest-split"><div class="helpnest-list"><p class="description">' . esc_html__( 'Yükleniyor…', 'helpnest' ) . '</p></div><div class="helpnest-detail"></div></div>';
break;
case 'helpnest-returns':
echo '<p class="description">' . esc_html__( 'Görsel model yalnızca öneri verir; karar sizindir. Onayladığınızda WooCommerce siparişine iade kaydı eklenebilir; para otomatik gönderilmez, ödemeyi siz yaparsınız. Ret kararı siparişe not olarak yazılır.', 'helpnest' ) . '</p>';
echo '<div id="helpnest-returns" class="helpnest-split"><div class="helpnest-list"><p class="description">' . esc_html__( 'Yükleniyor…', 'helpnest' ) . '</p></div><div class="helpnest-detail"></div></div>';
break;
case 'helpnest-train':
echo '<p class="description">' . esc_html__( 'Asistana kendi soru-cevaplarınızı öğretin ve cevaplayamadığı müşteri sorularına cevap yazın.', 'helpnest' ) . '</p><div id="helpnest-train"></div>';
break;
case 'helpnest-insights':
echo '<div id="helpnest-insights"><p class="description">' . esc_html__( 'Yükleniyor…', 'helpnest' ) . '</p></div>';
break;
case 'helpnest-models':
echo '<div id="helpnest-models"><p class="description">' . esc_html__( 'Yükleniyor…', 'helpnest' ) . '</p></div>';
break;
default:
echo '<div id="helpnest-overview"><p class="description">' . esc_html__( 'Yükleniyor…', 'helpnest' ) . '</p></div>';
}
echo '</div>';
}

private static function connect_box() {
$s = HelpNest_Settings::get();
?>
<div class="card helpnest-card">
<h2><?php esc_html_e( 'HelpNest\'e bağlan', 'helpnest' ); ?></h2>
<p><?php esc_html_e( 'Düğmeye bastığınızda HelpNest sayfası açılır. Giriş yapıp bağlantıyı onaylayınca buraya dönersiniz; anahtarlar otomatik kurulur.', 'helpnest' ); ?></p>
<form method="post" action="<?php echo esc_url( admin_url( 'admin-post.php' ) ); ?>">
<input type="hidden" name="action" value="helpnest_connect" />
<?php wp_nonce_field( 'helpnest_connect' ); ?>
<table class="form-table" role="presentation">
<tr>
<th scope="row"><label for="helpnest-server"><?php esc_html_e( 'HelpNest adresi', 'helpnest' ); ?></label></th>
<td><input id="helpnest-server" name="server_url" type="url" class="regular-text" required value="<?php echo esc_attr( $s['server_url'] ); ?>" placeholder="https://app.helpnest.example" /></td>
</tr>
<tr>
<th scope="row"><label for="helpnest-level"><?php esc_html_e( 'İşlem seviyesi', 'helpnest' ); ?></label></th>
<td>
<select id="helpnest-level" name="action_level">
<option value="catalog_only" <?php selected( $s['action_level'], 'catalog_only' ); ?>><?php esc_html_e( 'Yalnızca katalog (pilot için önerilen)', 'helpnest' ); ?></option>
<option value="order_read" <?php selected( $s['action_level'], 'order_read' ); ?>><?php esc_html_e( 'Sipariş durumunu okuyabilir', 'helpnest' ); ?></option>
<option value="return_request" <?php selected( $s['action_level'], 'return_request' ); ?>><?php esc_html_e( 'Temsilci onaylı iade talebi açabilir', 'helpnest' ); ?></option>
</select>
<p class="description"><?php esc_html_e( 'Seviyeye göre salt okunur ya da okuma/yazma (yalnızca sipariş notu için) WooCommerce REST anahtarı otomatik üretilir.', 'helpnest' ); ?></p>
</td>
</tr>
</table>
<?php submit_button( __( 'HelpNest\'e bağlan', 'helpnest' ) ); ?>
</form>
<h3><?php esc_html_e( 'HelpNest sunucusuna gönderilen veriler', 'helpnest' ); ?></h3>
<ul class="ul-disc">
<li><?php esc_html_e( 'Site adresi ve mağaza adı (bağlanırken).', 'helpnest' ); ?></li>
<li><?php esc_html_e( 'Widget\'a yazılan müşteri mesajları.', 'helpnest' ); ?></li>
<li><?php esc_html_e( 'Oturum açmış müşterinin WooCommerce kimliği ve e-postasının SHA-256 özeti (e-postanın kendisi değil).', 'helpnest' ); ?></li>
<li><?php esc_html_e( 'Ürün ve sipariş bilgileri: HelpNest bunları üretilen REST anahtarıyla yalnızca müşterinin sorusu üzerine okur.', 'helpnest' ); ?></li>
<li><?php esc_html_e( 'Sipariş durumu değişiklikleri (webhook).', 'helpnest' ); ?></li>
</ul>
</div>
<?php
}

private static function page_setup() {
$s = HelpNest_Settings::get();
if ( ! HelpNest_Settings::is_connected() ) {
self::connect_box();
return;
}
?>
<div id="helpnest-setup-status" class="card helpnest-card"><p class="description"><?php esc_html_e( 'Bağlantı durumu yükleniyor…', 'helpnest' ); ?></p></div>

<div class="card helpnest-card">
<h2><?php esc_html_e( 'Politika belgesi', 'helpnest' ); ?></h2>
<p><?php esc_html_e( 'İade, kargo, iptal ve ödeme koşullarını içeren PDF (en fazla 10 MB). Asistan cevaplarını bu belgeden verir; widget anahtarı bu adımdan sonra açılır.', 'helpnest' ); ?></p>
<form id="helpnest-pdf-form"><input type="file" name="file" accept="application/pdf" required /> <button class="button button-primary" type="submit"><?php esc_html_e( 'Yükle', 'helpnest' ); ?></button> <span class="helpnest-msg"></span></form>
</div>

<div class="card helpnest-card">
<h2><?php esc_html_e( 'Politika içeriği ve asistanın öğrendikleri', 'helpnest' ); ?></h2>
<div id="helpnest-policy-content"><p class="description"><?php esc_html_e( 'Yükleniyor…', 'helpnest' ); ?></p></div>
</div>

<div class="card helpnest-card">
<h2><?php esc_html_e( 'Sohbet görünümü', 'helpnest' ); ?></h2>
<div class="helpnest-widget-editor">
<form id="helpnest-widget-form">
<fieldset disabled>
<table class="form-table" role="presentation">
<tr><th scope="row"><label for="hn-widget-position"><?php esc_html_e( 'Destek düğmesinin konumu', 'helpnest' ); ?></label></th><td><select id="hn-widget-position" name="position"><option value="right"><?php esc_html_e( 'Sağ alt', 'helpnest' ); ?></option><option value="left"><?php esc_html_e( 'Sol alt', 'helpnest' ); ?></option></select></td></tr>
<tr><th scope="row"><label for="hn-widget-color"><?php esc_html_e( 'Destek düğmesinin rengi', 'helpnest' ); ?></label></th><td><input id="hn-widget-color" type="color" name="color" value="#2f6f4f" /></td></tr>
<tr><th scope="row"><label for="hn-chat-theme"><?php esc_html_e( 'Sohbet teması', 'helpnest' ); ?></label></th><td><select id="hn-chat-theme" name="theme">
	<option value="classic" data-header="#1e1b4b" data-accent="#4338ca"><?php esc_html_e( 'Klasik', 'helpnest' ); ?></option>
	<option value="airy" data-header="#d8ede0" data-accent="#166554"><?php esc_html_e( 'Ferah', 'helpnest' ); ?></option>
	<option value="night" data-header="#24263b" data-accent="#c4b5fd"><?php esc_html_e( 'Gece', 'helpnest' ); ?></option>
</select></td></tr>
<tr><th scope="row"><label for="hn-chat-header"><?php esc_html_e( 'Sohbet başlığı', 'helpnest' ); ?></label></th><td><div class="helpnest-color-control">
	<input id="hn-chat-header" type="color" name="chatHeaderColor" value="#1e1b4b" disabled />
	<label><input type="checkbox" name="customHeader" /> <?php esc_html_e( 'Özel renk', 'helpnest' ); ?></label>
</div></td></tr>
<tr><th scope="row"><label for="hn-chat-accent"><?php esc_html_e( 'Mesaj balonu ve gönder düğmesi', 'helpnest' ); ?></label></th><td><div class="helpnest-color-control">
	<input id="hn-chat-accent" type="color" name="chatAccentColor" value="#4338ca" disabled />
	<label><input type="checkbox" name="customAccent" /> <?php esc_html_e( 'Özel renk', 'helpnest' ); ?></label>
</div></td></tr>
<tr><th scope="row"><label for="hn-widget-greeting"><?php esc_html_e( 'Karşılama cümlesi', 'helpnest' ); ?></label></th><td><input id="hn-widget-greeting" type="text" name="greeting" class="regular-text" maxlength="200" placeholder="<?php esc_attr_e( 'Boş bırakılırsa mağaza adıyla varsayılan cümle', 'helpnest' ); ?>" /></td></tr>
</table>
<button class="button button-primary" type="submit"><?php esc_html_e( 'Görünümü kaydet', 'helpnest' ); ?></button>
</fieldset>
<p class="helpnest-msg" role="status"></p>
</form>
<figure class="helpnest-widget-preview" id="hn-widget-preview">
	<figcaption><?php esc_html_e( 'Canlı önizleme', 'helpnest' ); ?></figcaption>
	<iframe title="<?php esc_attr_e( 'Sohbet teması önizlemesi', 'helpnest' ); ?>" data-src="<?php echo esc_url( trailingslashit( $s['server_url'] ) . 'embed.html' ); ?>"></iframe>
	<div class="helpnest-launcher-preview"><span><?php esc_html_e( 'Destek', 'helpnest' ); ?></span></div>
</figure>
</div>
<form method="post" action="<?php echo esc_url( admin_url( 'admin-post.php' ) ); ?>" class="helpnest-inline">
<input type="hidden" name="action" value="helpnest_display" />
<?php wp_nonce_field( 'helpnest_display' ); ?>
<p><label><input type="checkbox" name="enabled" value="1" <?php checked( ! empty( $s['enabled'] ) ); ?> /> <?php esc_html_e( 'Widget\'ı mağazada göster', 'helpnest' ); ?></label></p>
<?php submit_button( __( 'Kaydet', 'helpnest' ), 'secondary', 'submit', false ); ?>
</form>
</div>

<div class="card helpnest-card">
<h2><?php esc_html_e( 'Ürünler ve görsel iade modeli', 'helpnest' ); ?></h2>
<div id="helpnest-classes"><p class="description"><?php esc_html_e( 'Yükleniyor…', 'helpnest' ); ?></p></div>
</div>

<div class="card helpnest-card">
<h2><?php esc_html_e( 'Siteyi öğren', 'helpnest' ); ?></h2>
<p class="description"><?php esc_html_e( 'Asistan yayımlanmış sayfa, yazı ve ürünlerinizden öğrenir ve cevapta kaynak sayfayı gösterir. Sepet, ödeme, hesabım, şifreli, taslak ve noindex sayfalar hiç gönderilmez. Sayfa kaydettiğinizde değişiklik kendiliğinden gönderilir.', 'helpnest' ); ?></p>
<div id="helpnest-learn"><p class="description"><?php esc_html_e( 'Yükleniyor…', 'helpnest' ); ?></p></div>
</div>

<div class="card helpnest-card">
<h2><?php esc_html_e( 'Bağlantıyı kes', 'helpnest' ); ?></h2>
<p><?php esc_html_e( 'HelpNest anahtarları bu siteden ve HelpNest\'ten silinir, WooCommerce REST anahtarı iptal edilir, webhook kaldırılır.', 'helpnest' ); ?></p>
<form method="post" action="<?php echo esc_url( admin_url( 'admin-post.php' ) ); ?>" onsubmit="return confirm('<?php echo esc_js( __( 'Bağlantı kesilsin mi?', 'helpnest' ) ); ?>');">
<input type="hidden" name="action" value="helpnest_disconnect" />
<?php wp_nonce_field( 'helpnest_disconnect' ); ?>
<?php submit_button( __( 'Bağlantıyı kes', 'helpnest' ), 'delete', 'submit', false ); ?>
</form>
</div>
<?php
}
}
