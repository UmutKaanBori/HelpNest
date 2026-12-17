<?php
// Eklentinin saf anahtar fonksiyonunu WordPress olmadan çalıştırır (tests/WooTests.cs uyum testi).
// Kullanım: php token.php <gizli> <widget-anahtarı> <müşteri-id> <e-posta> <son-kullanma> <nonce>
define('ABSPATH', __DIR__);
function add_action($hook, $callback, $priority = 10, $args = 1) {}
function wp_json_encode($data) { return json_encode($data); }
require __DIR__ . '/../../adapters/woocommerce-plugin/helpnest-connector/helpnest-connector.php';
if ($argc !== 7) {
    fwrite(STDERR, "6 bağımsız değişken gerekli\n");
    exit(2);
}
echo helpnest_connector_build_customer_token($argv[1], $argv[2], (int) $argv[3], $argv[4], (int) $argv[5], $argv[6]);
