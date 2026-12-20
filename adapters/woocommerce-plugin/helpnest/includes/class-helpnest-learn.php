<?php
/**
 * Siteyi öğren (Prompt 05): yayımlanmış sayfa, yazı ve ürünlerin metni imzalı kanaldan HelpNest'e gönderilir.
 * Hiç gönderilmeyenler: WooCommerce sepet, ödeme ve hesabım sayfaları; şifreli, özel ve taslak içerik; noindex işaretli
 * sayfalar (Yoast / Rank Math) ve "helpnest_learn_skip" süzgecinin dışladıkları. Sahibin hariç tuttuğu sayfaların içeriği de gönderilmez.
 * Tam eşzamanlama: önce özet listesi (manifest), sonra yalnızca değişen sayfaların içeriği. Artımlı: save_post, deleted_post,
 * transition_post_status kancaları; istekler sayfa yanıtından sonra (shutdown) gönderilir.
 *
 * @package HelpNest
 */
if ( ! defined( 'ABSPATH' ) ) {
	exit;
}
class HelpNest_Learn {
	const BATCH = 20;
	/** @var array<int, true> */
	private static $upserts = array();
	/** @var array<string, true> */
	private static $deletes = array();

	public static function init() {
		add_action( 'save_post', array( __CLASS__, 'on_save' ), 20, 2 );
		add_action( 'transition_post_status', array( __CLASS__, 'on_transition' ), 10, 3 );
		add_action( 'deleted_post', array( __CLASS__, 'on_deleted' ), 10, 1 );
		add_action( 'shutdown', array( __CLASS__, 'flush' ) );
		add_action( 'rest_api_init', array( __CLASS__, 'routes' ) );
	}

	public static function routes() {
		register_rest_route(
			'helpnest/v1',
			'/learn',
			array(
				'methods'             => 'POST',
				'callback'            => array( __CLASS__, 'rest_full_sync' ),
				'permission_callback' => array( 'HelpNest_Rest', 'can_manage' ),
			)
		);
	}

	public static function post_types() {
		$types = array( 'page', 'post' );
		if ( post_type_exists( 'product' ) ) {
			$types[] = 'product';
		}
		return (array) apply_filters( 'helpnest_learn_post_types', $types );
	}

	/** WooCommerce sepet, ödeme ve hesabım sayfa kimlikleri (wc_get_page_id). */
	public static function wc_page_ids() {
		$ids = array();
		if ( function_exists( 'wc_get_page_id' ) ) {
			foreach ( array( 'cart', 'checkout', 'myaccount' ) as $p ) {
				$id = (int) wc_get_page_id( $p );
				if ( $id > 0 ) {
					$ids[] = $id;
				}
			}
		}
		return $ids;
	}

	/**
	 * Gönderilmeme nedeni; boş dizge ise sayfa öğrenilebilir.
	 *
	 * @param WP_Post $post Yazı.
	 */
	public static function skip_reason( $post ) {
		if ( ! $post instanceof WP_Post ) {
			return 'yok';
		}
		if ( ! in_array( $post->post_type, self::post_types(), true ) ) {
			return 'tür';
		}
		if ( 'publish' !== $post->post_status ) {
			return 'yayımlanmamış';
		}
		if ( '' !== (string) $post->post_password ) {
			return 'şifreli';
		}
		if ( in_array( (int) $post->ID, self::wc_page_ids(), true ) ) {
			return 'sepet/ödeme/hesap';
		}
		if ( '1' === (string) get_post_meta( $post->ID, '_yoast_wpseo_meta-robots-noindex', true ) ) {
			return 'noindex';
		}
		$rank = get_post_meta( $post->ID, 'rank_math_robots', true );
		if ( is_array( $rank ) && in_array( 'noindex', $rank, true ) ) {
			return 'noindex';
		}
		if ( apply_filters( 'helpnest_learn_skip', false, $post ) ) {
			return 'süzgeç';
		}
		return '';
	}

	public static function key( $post_id ) {
		return 'wp:' . (int) $post_id;
	}

	/**
	 * Gönderilecek sayfa. Ürünlerde fiyat ve stok gönderilmez (HelpNest bunları WooCommerce API'sinden okur).
	 *
	 * @param WP_Post $post Yazı.
	 */
	public static function payload( $post ) {
		$title = wp_strip_all_tags( get_the_title( $post ) );
		if ( 'product' === $post->post_type ) {
			$html = '<p>' . $post->post_excerpt . '</p>' . $post->post_content;
			$kind = 'product';
		} else {
			$html = apply_filters( 'the_content', $post->post_content ); // phpcs:ignore WordPress.NamingConventions.PrefixAllGlobals
			$kind = 'post' === $post->post_type ? 'post' : 'page';
		}
		$html = (string) $html;
		return array(
			'key'   => self::key( $post->ID ),
			'url'   => get_permalink( $post ),
			'title' => $title,
			'kind'  => $kind,
			'html'  => $html,
			'hash'  => substr( hash( 'sha256', $title . "\n" . $html ), 0, 32 ),
		);
	}

	/** Öğrenilebilir tüm içerik kimlikleri. */
	public static function learnable_ids() {
		$q   = new WP_Query(
			array(
				'post_type'      => self::post_types(),
				'post_status'    => 'publish',
				'posts_per_page' => -1,
				'fields'         => 'ids',
				'no_found_rows'  => true,
				'orderby'        => 'ID',
				'order'          => 'ASC',
			)
		);
		$ids = array();
		foreach ( $q->posts as $id ) {
			if ( '' === self::skip_reason( get_post( $id ) ) ) {
				$ids[] = (int) $id;
			}
		}
		return $ids;
	}

	/** Tam eşzamanlama. Dönüş: sayılar ya da WP_Error. */
	public static function full_sync() {
		if ( ! HelpNest_Settings::is_connected() ) {
			return new WP_Error( 'helpnest_not_connected', __( 'HelpNest bağlantısı yok.', 'helpnest' ) );
		}
		$payloads = array();
		foreach ( self::learnable_ids() as $id ) {
			$payloads[ self::key( $id ) ] = self::payload( get_post( $id ) );
		}
		$manifest = array();
		foreach ( $payloads as $k => $p ) {
			$manifest[] = array(
				'key'  => $k,
				'hash' => $p['hash'],
				'url'  => $p['url'],
				'kind' => $p['kind'],
			);
		}
		$r = HelpNest_Client::signed( 'POST', '/api/site/v1/knowledge/manifest', array( 'pages' => $manifest ) );
		if ( is_wp_error( $r ) ) {
			return $r;
		}
		if ( 200 !== $r['status'] || ! is_array( $r['body'] ) ) {
			return new WP_Error( 'helpnest_learn', is_array( $r['body'] ) && isset( $r['body']['detail'] ) ? (string) $r['body']['detail'] : 'HTTP ' . $r['status'] );
		}
		$excluded = array_flip( isset( $r['body']['excluded'] ) ? (array) $r['body']['excluded'] : array() );
		$need     = array();
		foreach ( (array) $r['body']['need'] as $k ) {
			if ( isset( $payloads[ $k ] ) && ! isset( $excluded[ $k ] ) ) {
				$need[] = $payloads[ $k ];
			}
		}
		$sent = 0;
		foreach ( array_chunk( $need, self::BATCH ) as $batch ) {
			$res = self::send_pages( $batch );
			if ( is_wp_error( $res ) ) {
				return $res;
			}
			$sent += count( $batch );
		}
		update_option( 'helpnest_last_learn', gmdate( 'c' ), false );
		return array(
			'total'     => count( $payloads ),
			'sent'      => $sent,
			'unchanged' => count( $payloads ) - $sent - count( array_intersect_key( $payloads, $excluded ) ),
			'excluded'  => count( array_intersect_key( $payloads, $excluded ) ),
		);
	}

	private static function send_pages( array $pages ) {
		$clean = array_map(
			function ( $p ) {
				unset( $p['hash'] );
				return $p;
			},
			$pages
		);
		$r     = HelpNest_Client::signed( 'POST', '/api/site/v1/knowledge/pages', array( 'pages' => array_values( $clean ) ) );
		if ( is_wp_error( $r ) ) {
			return $r;
		}
		return 200 === $r['status'] ? true : new WP_Error( 'helpnest_learn', is_array( $r['body'] ) && isset( $r['body']['detail'] ) ? (string) $r['body']['detail'] : 'HTTP ' . $r['status'] );
	}

	public static function rest_full_sync() {
		$r = self::full_sync();
		if ( is_wp_error( $r ) ) {
			return new WP_REST_Response( array( 'detail' => $r->get_error_message() ), 502 );
		}
		return new WP_REST_Response( $r, 200 );
	}

	// ---------- Artımlı eşzamanlama ----------
	/**
	 * @param int     $post_id Kimlik.
	 * @param WP_Post $post    Yazı.
	 */
	public static function on_save( $post_id, $post ) {
		if ( wp_is_post_revision( $post_id ) || wp_is_post_autosave( $post_id ) || ! in_array( $post->post_type, self::post_types(), true ) ) {
			return;
		}
		if ( '' === self::skip_reason( $post ) ) {
			self::$upserts[ (int) $post_id ] = true;
			unset( self::$deletes[ self::key( $post_id ) ] );
		} else {
			self::$deletes[ self::key( $post_id ) ] = true;
			unset( self::$upserts[ (int) $post_id ] );
		}
	}

	public static function on_transition( $new_status, $old_status, $post ) {
		if ( 'publish' === $old_status && 'publish' !== $new_status && $post instanceof WP_Post ) {
			self::$deletes[ self::key( $post->ID ) ] = true;
			unset( self::$upserts[ (int) $post->ID ] );
		}
	}

	public static function on_deleted( $post_id ) {
		self::$deletes[ self::key( $post_id ) ] = true;
		unset( self::$upserts[ (int) $post_id ] );
	}

	/** Kuyruktaki değişiklikleri gönderir (yanıt sonrası). Hata sitenin çalışmasını engellemez; tam eşzamanlama telafi eder. */
	public static function flush() {
		if ( ( ! self::$upserts && ! self::$deletes ) || ! HelpNest_Settings::is_connected() ) {
			return;
		}
		if ( function_exists( 'fastcgi_finish_request' ) ) {
			fastcgi_finish_request();
		}
		$pages = array();
		foreach ( array_keys( self::$upserts ) as $id ) {
			$post = get_post( $id );
			if ( $post && '' === self::skip_reason( $post ) ) {
				$pages[] = self::payload( $post );
			}
		}
		$deletes         = array_keys( self::$deletes );
		self::$upserts   = array();
		self::$deletes   = array();
		foreach ( array_chunk( $pages, self::BATCH ) as $batch ) {
			self::send_pages( $batch );
		}
		if ( $deletes ) {
			HelpNest_Client::signed( 'POST', '/api/site/v1/knowledge/delete', array( 'keys' => $deletes ) );
		}
	}
}
