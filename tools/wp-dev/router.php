<?php
// PHP dahili sunucusu için WordPress yönlendiricisi: var olan dosya doğrudan sunulur, diğer istekler index.php'ye gider
// (kalıcı bağlantılar ve /wp-json/ için).
$root = $_SERVER['DOCUMENT_ROOT'];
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
