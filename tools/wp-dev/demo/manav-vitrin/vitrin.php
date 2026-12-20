<?php
/** Demo WooCommerce mağazasının müşteri vitrini. */

defined( 'ABSPATH' ) || exit;

add_action( 'wp_enqueue_scripts', function () {
	$stylesheet = __DIR__ . '/vitrin.css';
	wp_enqueue_style( 'helpnest-manav-vitrin', content_url( 'mu-plugins/manav-vitrin/vitrin.css' ), array(), (string) filemtime( $stylesheet ) );
} );

add_filter( 'body_class', function ( $classes ) {
	$classes[] = 'hn-vitrin';
	return $classes;
} );

add_filter( 'woocommerce_loop_add_to_cart_args', function ( $args, $product ) {
	if ( isset( $args['attributes']['aria-label'] ) && $product->is_type( 'simple' ) && $product->is_purchasable() && $product->is_in_stock() ) {
		$args['attributes']['aria-label'] = sprintf( '%s ürününü sepete ekle', $product->get_name() );
	}
	return $args;
}, 10, 2 );

function helpnest_demo_vitrin_baglanti( $path, $label ) {
	$page = get_page_by_path( $path );
	if ( $page && 'publish' === $page->post_status ) {
		printf( '<a href="%s">%s</a>', esc_url( get_permalink( $page ) ), esc_html( $label ) );
	}
}

function helpnest_demo_vitrin_marka( $shop ) {
	?>
	<a class="hn-vitrin-marka" href="<?php echo esc_url( $shop ); ?>">
		<span class="hn-vitrin-yaprak" aria-hidden="true"></span>Gazi Manav
	</a>
	<?php
}

function helpnest_demo_vitrin_header( $shop ) {
	?>
	<header class="hn-vitrin-header">
		<div class="hn-vitrin-ust">
			<div class="hn-vitrin-icerik">
				<?php helpnest_demo_vitrin_baglanti( 'kargo-ve-teslimat', '250 TL ve üzeri ücretsiz kargo' ); ?>
				<span>Örnek mağaza</span>
			</div>
		</div>
		<div class="hn-vitrin-icerik hn-vitrin-header-satir">
			<?php helpnest_demo_vitrin_marka( $shop ); ?>
			<form class="hn-vitrin-arama" role="search" aria-label="Ürün ara" action="<?php echo esc_url( home_url( '/' ) ); ?>" method="get">
				<label class="screen-reader-text" for="hn-vitrin-ara">Ürün adı</label>
				<input id="hn-vitrin-ara" type="search" name="s" value="<?php echo esc_attr( is_search() ? get_search_query( false ) : '' ); ?>" placeholder="Domates, elma, patates…" required>
				<input type="hidden" name="post_type" value="product">
				<button type="submit">Ara</button>
			</form>
			<div class="hn-vitrin-hesap">
				<?php echo do_blocks( '<!-- wp:woocommerce/customer-account {"displayStyle":"text_only"} /--><!-- wp:woocommerce/mini-cart /-->' ); ?>
			</div>
		</div>
		<nav class="hn-vitrin-icerik hn-vitrin-menu" aria-label="Mağaza menüsü">
			<a href="<?php echo esc_url( $shop ); ?>"<?php echo is_shop() ? ' aria-current="page"' : ''; ?>>Tüm ürünler</a>
			<?php foreach ( array( 'meyve' => 'Meyve', 'sebze' => 'Sebze' ) as $slug => $label ) : ?>
				<?php
				$term = get_term_by( 'slug', $slug, 'product_cat' );
				$url  = $term ? get_term_link( $term ) : '';
				if ( ! $url || is_wp_error( $url ) ) {
					continue;
				}
				?>
				<a href="<?php echo esc_url( $url ); ?>"<?php echo is_product_category( $slug ) ? ' aria-current="page"' : ''; ?>><?php echo esc_html( $label ); ?></a>
			<?php endforeach; ?>
			<?php helpnest_demo_vitrin_baglanti( 'kampanyalar-ve-kuponlar', 'Kampanyalar' ); ?>
			<span class="hn-vitrin-menu-teslimat"><?php helpnest_demo_vitrin_baglanti( 'kargo-ve-teslimat', 'Kargo ve teslimat' ); ?></span>
		</nav>
	</header>
	<?php
}

function helpnest_demo_vitrin_footer( $shop ) {
	?>
	<footer class="hn-vitrin-footer">
		<div class="hn-vitrin-icerik hn-vitrin-footer-satir">
			<div><?php helpnest_demo_vitrin_marka( $shop ); ?><p>HelpNest ile çalışan örnek manav mağazası.</p></div>
			<nav aria-label="Alışveriş bilgileri">
				<strong>Alışveriş</strong>
				<?php helpnest_demo_vitrin_baglanti( 'kargo-ve-teslimat', 'Kargo ve teslimat' ); ?>
				<?php helpnest_demo_vitrin_baglanti( 'iade-ve-degisim', 'İade ve değişim' ); ?>
				<?php helpnest_demo_vitrin_baglanti( 'odeme-ve-fatura', 'Ödeme ve fatura' ); ?>
				<?php helpnest_demo_vitrin_baglanti( 'kampanyalar-ve-kuponlar', 'Kampanyalar' ); ?>
			</nav>
			<nav aria-label="Mağaza bilgileri">
				<strong>Gazi Manav</strong>
				<?php helpnest_demo_vitrin_baglanti( 'hakkimizda', 'Hakkımızda' ); ?>
				<?php helpnest_demo_vitrin_baglanti( 'sss', 'Sık sorulan sorular' ); ?>
				<?php helpnest_demo_vitrin_baglanti( 'iletisim', 'İletişim' ); ?>
				<?php helpnest_demo_vitrin_baglanti( 'gizlilik-ve-kvkk', 'Gizlilik ve KVKK' ); ?>
			</nav>
		</div>
		<p class="hn-vitrin-icerik hn-vitrin-foto-kaynak">Kapak fotoğrafı: <a href="https://unsplash.com/photos/a-grocery-store-aisle-stocked-with-fresh-produce-and-shelves-2h1O8DtRu3g">Tim Photoguy / Unsplash</a></p>
	</footer>
	<?php
}

add_filter( 'render_block_core/template-part', function ( $html, $block ) {
	$slug = $block['attrs']['slug'] ?? '';
	if ( ! function_exists( 'wc_get_page_permalink' ) || ! in_array( $slug, array( 'header', 'footer' ), true ) ) {
		return $html;
	}
	$shop = wc_get_page_permalink( 'shop' );
	ob_start();
	if ( 'header' === $slug ) {
		helpnest_demo_vitrin_header( $shop );
	} else {
		helpnest_demo_vitrin_footer( $shop );
	}
	return ob_get_clean();
}, 20, 2 );

add_filter( 'render_block_core/query-title', function ( $html ) {
	if ( ! function_exists( 'is_shop' ) || ! is_shop() || is_paged() || isset( $_GET['orderby'] ) ) {
		return $html;
	}
	ob_start();
	?>
	<section class="hn-vitrin-karsilama alignwide" aria-labelledby="hn-vitrin-baslik">
		<div class="hn-vitrin-karsilama-metin">
			<h1 id="hn-vitrin-baslik">Taze meyve<br>
				ve sebze</h1>
			<p>Her sabah halden seçiyoruz, aynı gün paketliyoruz.</p>
			<a class="hn-vitrin-dugme" href="#tezgah">Ürünlere göz at <span aria-hidden="true">↓</span></a>
		</div>
		<img src="<?php echo esc_url( content_url( 'mu-plugins/manav-vitrin/kapali-manav.webp' ) ); ?>" width="1260" height="825" fetchpriority="high" alt="Kapalı bir manavın ahşap kasalarında sergilenen meyve ve sebzeler">
	</section>
	<?php $iade = function_exists( 'wc_get_account_endpoint_url' ) ? wc_get_account_endpoint_url( 'iade-taleplerim' ) : home_url( '/' ); ?>
	<section class="hn-vitrin-bant alignwide" aria-label="Tazelik garantisi">
		<div>
			<span class="hn-vitrin-bant-rozet">TAZELİK GARANTİSİ</span>
			<h2>Gram hesabı yapmıyoruz. Biri çürükse, hepsi bizden!</h2>
			<p>Fotoğrafını yükleyin, yapay zekâ incelesin, tutar dakikalar içinde bakiyenize dönsün.</p>
		</div>
		<a class="hn-vitrin-bant-dugme" href="<?php echo esc_url( $iade ); ?>">Fotoğrafla iade →</a>
	</section>
	<div class="hn-vitrin-tezgah alignwide">
		<h2 id="tezgah">Ürünler</h2>
	</div>
	<?php
	return ob_get_clean();
} );
