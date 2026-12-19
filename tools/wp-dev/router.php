<?php
// PHP dahili sunucusu için WordPress yönlendiricisi: var olan dosya doğrudan sunulur, diğer istekler index.php'ye gider
// (kalıcı bağlantılar ve /wp-json/ için).
$root = $_SERVER['DOCUMENT_ROOT'];
// Test kanıtı: WooCommerce REST çağrıları (yöntem + yol) kurulum klasöründeki rest-calls.log dosyasına yazılır.
// HelpNest'in iade (refunds) uç noktasını hiç çağırmadığı uçtan uca testte bu günlükten denetlenir. Gövde ve sorgu yazılmaz.
if ( 0 === strpos( (string) parse_url( $_SERVER['REQUEST_URI'], PHP_URL_PATH ), '/wp-json/wc/' ) ) {
	file_put_contents( __DIR__ . '/rest-calls.log', gmdate( 'c' ) . ' ' . $_SERVER['REQUEST_METHOD'] . ' ' . parse_url( $_SERVER['REQUEST_URI'], PHP_URL_PATH ) . "\n", FILE_APPEND | LOCK_EX );
}
$path = urldecode( parse_url( $_SERVER['REQUEST_URI'], PHP_URL_PATH ) );
// Eklenti klasörü bir dizin bağlantısı (junction) olduğundan realpath kökün dışına çıkar; bu yüzden yol "..' içermiyorsa
// kök altındaki yol olduğu gibi kullanılır.
$file = ( false === strpos( $path, '..' ) && file_exists( $root . $path ) ) ? $root . $path : false;
if ( false !== $file ) {
	if ( is_file( $file ) ) {
		if ( substr( $file, -4 ) === '.php' ) {
			chdir( dirname( $file ) );
			$_SERVER['SCRIPT_NAME'] = $path;
			$_SERVER['SCRIPT_FILENAME'] = $file;
			require $file;
			return true;
		}
		return false;
	}
	// Apache'deki gibi: klasör adresi '/' ile bitmiyorsa yönlendir. Yoksa /wp-admin sayfasındaki göreli bağlantılar
	// (admin.php?page=...) kökteki /admin.php'ye gider ve "Sayfa bulunamadı" çıkar.
	if ( is_dir( $file ) && '/' !== substr( $path, -1 ) ) {
		$query = (string) parse_url( $_SERVER['REQUEST_URI'], PHP_URL_QUERY );
		header( 'Location: ' . $path . '/' . ( '' !== $query ? '?' . $query : '' ), true, 301 );
		return true;
	}
	if ( is_dir( $file ) && is_file( $file . '/index.php' ) ) {
		chdir( $file );
		$_SERVER['SCRIPT_NAME'] = rtrim( $path, '/' ) . '/index.php';
		$_SERVER['SCRIPT_FILENAME'] = $file . '/index.php';
		require $file . '/index.php';
		return true;
	}
}
chdir( $root );
$_SERVER['SCRIPT_NAME'] = '/index.php';
$_SERVER['SCRIPT_FILENAME'] = $root . '/index.php';
require $root . '/index.php';
