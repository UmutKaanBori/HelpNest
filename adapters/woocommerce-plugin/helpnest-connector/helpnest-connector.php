<?php
/**
 * Plugin Name: HelpNest Connector
 * Description: WooCommerce mağazasına HelpNest destek widget'ını bağlar.
 * Version: 0.1.0
 * Requires PHP: 7.4
 * Text Domain: helpnest-connector
 */

if (!defined('ABSPATH')) {
    exit;
}

const HELPNEST_CONNECTOR_OPTION = 'helpnest_connector_settings';

function helpnest_connector_options() {
    $saved = get_option(HELPNEST_CONNECTOR_OPTION, array());
    return wp_parse_args(is_array($saved) ? $saved : array(), array(
        'base_url' => '',
        'widget_key' => '',
        'enabled' => false,
    ));
}

function helpnest_connector_valid_url($url) {
    $parts = wp_parse_url($url);
    if (!is_array($parts) || empty($parts['scheme']) || empty($parts['host']) ||
        isset($parts['user']) || isset($parts['pass']) || isset($parts['query']) || isset($parts['fragment']) ||
        (isset($parts['path']) && $parts['path'] !== '' && $parts['path'] !== '/')) {
        return false;
    }
    $scheme = strtolower($parts['scheme']);
    $host = strtolower($parts['host']);
    return $scheme === 'https' || ($scheme === 'http' && in_array($host, array('localhost', '127.0.0.1', '::1'), true));
}

function helpnest_connector_sanitize($input) {
    $previous = helpnest_connector_options();
    if (!is_array($input)) {
        return $previous;
    }
    $url = untrailingslashit(esc_url_raw(trim((string) ($input['base_url'] ?? ''))));
    $key = strtoupper(sanitize_text_field($input['widget_key'] ?? ''));
    $enabled = !empty($input['enabled']);

    // Genel widget anahtarı gizli değildir; WooCommerce REST anahtarları bu ayara asla yazılmaz.
    if ($url !== '' && !helpnest_connector_valid_url($url)) {
        add_settings_error(HELPNEST_CONNECTOR_OPTION, 'invalid_url', 'HelpNest adresi HTTPS olmalı; yalnızca yerel sunucuda HTTP kullanılabilir.');
        return $previous;
    }
    if ($key !== '' && !preg_match('/^HN-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{4}$/', $key)) {
        add_settings_error(HELPNEST_CONNECTOR_OPTION, 'invalid_key', 'Geçerli bir HelpNest widget anahtarı girin.');
        return $previous;
    }
    if ($enabled && ($url === '' || $key === '')) {
        add_settings_error(HELPNEST_CONNECTOR_OPTION, 'missing_settings', 'Widget açılmadan önce HelpNest adresi ve anahtar gerekli.');
        return $previous;
    }
    return array('base_url' => $url, 'widget_key' => $key, 'enabled' => $enabled);
}

add_action('admin_init', function () {
    register_setting('helpnest_connector', HELPNEST_CONNECTOR_OPTION, array(
        'type' => 'array',
        'sanitize_callback' => 'helpnest_connector_sanitize',
    ));
});

add_action('admin_menu', function () {
    if (class_exists('WooCommerce')) {
        add_submenu_page('woocommerce', 'HelpNest Bağlantısı', 'HelpNest', 'manage_woocommerce', 'helpnest-connector', 'helpnest_connector_page');
    } else {
        add_options_page('HelpNest Bağlantısı', 'HelpNest', 'manage_options', 'helpnest-connector', 'helpnest_connector_page');
    }
});

function helpnest_connector_status($options) {
    if ($options['base_url'] === '' || $options['widget_key'] === '') {
        return 'Bağlantı bilgileri henüz kaydedilmedi.';
    }
    $url = $options['base_url'] . '/api/widget/config?key=' . rawurlencode($options['widget_key']);
    $response = wp_remote_get($url, array('timeout' => 3, 'redirection' => 0));
    if (is_wp_error($response) || wp_remote_retrieve_response_code($response) !== 200) {
        return 'HelpNest bağlantısı doğrulanamadı. Uygulamanın çalıştığını ve anahtarın doğru olduğunu kontrol edin.';
    }
    $data = json_decode(wp_remote_retrieve_body($response), true);
    if (!is_array($data) || !isset($data['widgetKey']) ||
        !hash_equals($options['widget_key'], (string) $data['widgetKey'])) {
        return 'HelpNest beklenen mağaza anahtarını doğrulamadı.';
    }
    return 'Bağlantı doğrulandı: ' . sanitize_text_field($data['storeName'] ?? 'Mağaza');
}

function helpnest_connector_page() {
    if (!current_user_can('manage_woocommerce') && !current_user_can('manage_options')) {
        wp_die(esc_html__('Bu sayfaya erişim izniniz yok.', 'helpnest-connector'));
    }
    $options = helpnest_connector_options();
    ?>
    <div class="wrap">
        <h1>HelpNest Bağlantısı</h1>
        <?php settings_errors(HELPNEST_CONNECTOR_OPTION); ?>
        <?php if (!class_exists('WooCommerce')) : ?>
            <div class="notice notice-warning"><p>WooCommerce etkin değil. Widget mağazada gösterilmeyecek.</p></div>
        <?php endif; ?>
        <p>HelpNest hesabınızdaki mağaza widget anahtarını girin. Bu bağlantı destek sohbetini açar; sipariş ve ödeme işlemleri için ayrıca güvenli müşteri bağlantısı gerekir.</p>
        <form method="post" action="options.php">
            <?php settings_fields('helpnest_connector'); ?>
            <table class="form-table" role="presentation">
                <tr>
                    <th scope="row"><label for="helpnest-base-url">HelpNest adresi</label></th>
                    <td><input id="helpnest-base-url" name="<?php echo esc_attr(HELPNEST_CONNECTOR_OPTION); ?>[base_url]" type="url" class="regular-text" value="<?php echo esc_attr($options['base_url']); ?>" placeholder="http://127.0.0.1:5090" /></td>
                </tr>
                <tr>
                    <th scope="row"><label for="helpnest-widget-key">Widget anahtarı</label></th>
                    <td><input id="helpnest-widget-key" name="<?php echo esc_attr(HELPNEST_CONNECTOR_OPTION); ?>[widget_key]" type="text" class="regular-text" value="<?php echo esc_attr($options['widget_key']); ?>" autocomplete="off" placeholder="HN-XXXX-XXXX-XXXX" /></td>
                </tr>
                <tr>
                    <th scope="row">Mağazada göster</th>
                    <td><label><input name="<?php echo esc_attr(HELPNEST_CONNECTOR_OPTION); ?>[enabled]" type="checkbox" value="1" <?php checked($options['enabled']); ?> /> Destek widget'ını aç</label></td>
                </tr>
            </table>
            <?php submit_button('Bağlantıyı kaydet'); ?>
        </form>
        <p><strong>Durum:</strong> <?php echo esc_html(helpnest_connector_status($options)); ?></p>
        <p>Ürün ve stok bağlantısı için WooCommerce REST anahtarını HelpNest sunucusunda tanımlayın. REST anahtarını bu sayfaya veya tarayıcı koduna girmeyin.</p>
    </div>
    <?php
}

add_action('wp_enqueue_scripts', function () {
    if (!class_exists('WooCommerce')) {
        return;
    }
    $options = helpnest_connector_options();
    if (!$options['enabled'] || !helpnest_connector_valid_url($options['base_url']) ||
        !preg_match('/^HN-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{4}$/', $options['widget_key'])) {
        return;
    }
    // Anahtar yalnızca anonim destek widget'ını tanımlar; müşterinin WooCommerce oturumu aktarılmaz.
    $src = $options['base_url'] . '/widget.js?key=' . rawurlencode($options['widget_key']);
    wp_enqueue_script('helpnest-widget', esc_url_raw($src), array(), null, true);
});
