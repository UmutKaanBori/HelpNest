<?php
/**
 * Hesabım → İade taleplerim. Uygun siparişler WooCommerce'ten listelenir; talep ve fotoğraflar imzalı kanaldan HelpNest'e
 * iletilir (WordPress ortam kütüphanesine eklenmez). Sahiplik, süre ve mükerrer talep HelpNest'te yeniden doğrulanır.
 *
 * @package HelpNest
 */

if ( ! defined( 'ABSPATH' ) ) {
	exit;
}

class HelpNest_Account {
	const ENDPOINT = 'iade-taleplerim';

	public static function init() {
		add_action( 'init', array( __CLASS__, 'endpoint' ) );
		add_filter( 'query_vars', array( __CLASS__, 'query_vars' ) );
		add_filter( 'woocommerce_account_menu_items', array( __CLASS__, 'menu' ) );
		add_action( 'woocommerce_account_' . self::ENDPOINT . '_endpoint', array( __CLASS__, 'render' ) );
		add_action( 'template_redirect', array( __CLASS__, 'handle_post' ) );
		add_action( 'woocommerce_order_refunded', array( __CLASS__, 'refunded' ), 10, 2 );
	}

	public static function endpoint() {
		add_rewrite_endpoint( self::ENDPOINT, EP_ROOT | EP_PAGES );
		// Eklenti güncellenip yeniden etkinleştirilmeden de uç nokta çalışsın: kurallar sürüm başına bir kez yenilenir.
		if ( get_option( 'helpnest_rewrite_version' ) !== HELPNEST_VERSION ) {
			flush_rewrite_rules( false );
			update_option( 'helpnest_rewrite_version', HELPNEST_VERSION, true );
		}
	}

	public static function query_vars( $vars ) {
		$vars[] = self::ENDPOINT;
		return $vars;
	}

	public static function menu( $items ) {
		if ( ! HelpNest_Settings::is_connected() ) {
			return $items;
		}
		$out = array();
		foreach ( $items as $key => $label ) {
			$out[ $key ] = $label;
			if ( 'orders' === $key ) {
				$out[ self::ENDPOINT ] = __( 'İade taleplerim', 'helpnest' );
			}
		}
		if ( ! isset( $out[ self::ENDPOINT ] ) ) {
			$out[ self::ENDPOINT ] = __( 'İade taleplerim', 'helpnest' );
		}
		return $out;
	}

	/** WooCommerce'te iade kaydı oluşunca HelpNest'e bildirilir; onaylı talep "iade edildi" olur. */
	public static function refunded( $order_id, $refund_id ) {
		if ( HelpNest_Settings::is_connected() ) {
			HelpNest_Client::signed( 'POST', '/api/site/v1/returns/refunded', array( 'order_id' => (int) $order_id ) );
		}
	}

	/** Uygun siparişler: müşterinin tamamlanmış ve iade süresi dolmamış siparişleri. */
	public static function eligible_orders( $customer_id, $return_days ) {
		$orders = wc_get_orders( array( 'customer_id' => $customer_id, 'status' => array( 'completed' ), 'limit' => 20, 'orderby' => 'date', 'order' => 'DESC' ) );
		$cut    = time() - (int) $return_days * DAY_IN_SECONDS;
		return array_values( array_filter( $orders, function ( $o ) use ( $cut ) {
			$done = $o->get_date_completed();
			return $done && $done->getTimestamp() >= $cut;
		} ) );
	}

	private static function notice_key() {
		return 'helpnest_return_notice_' . get_current_user_id();
	}

	public static function handle_post() {
		if ( ! isset( $_POST['helpnest_return'] ) || ! is_user_logged_in() ) {
			return;
		}
		if ( ! isset( $_POST['_wpnonce'] ) || ! wp_verify_nonce( sanitize_key( wp_unslash( $_POST['_wpnonce'] ) ), 'helpnest_return' ) ) {
			wp_die( esc_html__( 'Oturum doğrulanamadı; sayfayı yenileyip tekrar deneyin.', 'helpnest' ), 403 );
		}
		$line = isset( $_POST['line'] ) ? sanitize_text_field( wp_unslash( $_POST['line'] ) ) : '';
		$parts = explode( ':', $line );
		$result = array( 'error', __( 'Ürün seçin.', 'helpnest' ) );
		if ( 2 === count( $parts ) ) {
			$result = self::send( (int) $parts[0], (int) $parts[1] );
		}
		set_transient( self::notice_key(), $result, 120 );
		wp_safe_redirect( wc_get_account_endpoint_url( self::ENDPOINT ) );
		exit;
	}

	private static function send( $order_id, $line_id ) {
		// Fotoğraflar: en fazla 3 dosya, her biri 8 MB. Tür doğrulaması içerikten HelpNest'te yapılır (uzantıya güvenilmez).
		$files = isset( $_FILES['photos'] ) ? $_FILES['photos'] : null; // phpcs:ignore WordPress.Security.ValidatedSanitizedInput
		$paths = array();
		if ( $files && is_array( $files['tmp_name'] ) ) {
			foreach ( $files['tmp_name'] as $i => $tmp ) {
				if ( '' === $tmp ) {
					continue;
				}
				if ( ! is_uploaded_file( $tmp ) || $files['size'][ $i ] > 8 * MB_IN_BYTES ) {
					return array( 'error', __( 'Her fotoğraf en fazla 8 MB olabilir.', 'helpnest' ) );
				}
				$paths[] = $tmp;
			}
		}
		if ( count( $paths ) < 1 || count( $paths ) > 3 ) {
			return array( 'error', __( '1–3 fotoğraf yükleyin.', 'helpnest' ) );
		}
		$fields = array(
			'customer_id' => (string) get_current_user_id(),
			'order_id'    => (string) $order_id,
			'line_id'     => (string) $line_id,
			'quantity'    => isset( $_POST['quantity'] ) ? (string) absint( wp_unslash( $_POST['quantity'] ) ) : '1', // phpcs:ignore WordPress.Security.NonceVerification.Missing
			'reason'      => isset( $_POST['reason'] ) ? sanitize_key( wp_unslash( $_POST['reason'] ) ) : '', // phpcs:ignore WordPress.Security.NonceVerification.Missing
			'description' => isset( $_POST['description'] ) ? sanitize_textarea_field( wp_unslash( $_POST['description'] ) ) : '', // phpcs:ignore WordPress.Security.NonceVerification.Missing
		);
		$boundary = 'hn' . bin2hex( random_bytes( 12 ) );
		$body     = '';
		foreach ( $fields as $name => $value ) {
			$body .= "--{$boundary}\r\nContent-Disposition: form-data; name=\"{$name}\"\r\n\r\n{$value}\r\n";
		}
		foreach ( $paths as $i => $path ) {
			$body .= "--{$boundary}\r\nContent-Disposition: form-data; name=\"photos\"; filename=\"foto-" . ( $i + 1 ) . "\"\r\nContent-Type: application/octet-stream\r\n\r\n"
				. file_get_contents( $path ) . "\r\n"; // phpcs:ignore WordPress.WP.AlternativeFunctions.file_get_contents_file_get_contents
		}
		$body .= "--{$boundary}--\r\n";
		$r = HelpNest_Client::signed( 'POST', '/api/site/v1/returns', $body, 'multipart/form-data; boundary=' . $boundary );
		if ( is_wp_error( $r ) ) {
			return array( 'error', __( 'Talep şu an gönderilemedi. Lütfen daha sonra tekrar deneyin.', 'helpnest' ) );
		}
		if ( 200 !== $r['status'] ) {
			return array( 'error', is_array( $r['body'] ) && isset( $r['body']['detail'] ) ? wp_strip_all_tags( (string) $r['body']['detail'] ) : __( 'Talep gönderilemedi.', 'helpnest' ) );
		}
		return array( 'success', is_array( $r['body'] ) && ! empty( $r['body']['detail'] ) ? wp_strip_all_tags( (string) $r['body']['detail'] ) : __( 'İade talebiniz alındı. Mağaza fotoğrafları inceleyip size dönecek.', 'helpnest' ) );
	}

	public static function render() {
		if ( ! HelpNest_Settings::is_connected() ) {
			echo '<p>' . esc_html__( 'İade talepleri şu an kullanılamıyor.', 'helpnest' ) . '</p>';
			return;
		}
		$notice = get_transient( self::notice_key() );
		if ( is_array( $notice ) ) {
			delete_transient( self::notice_key() );
			wc_print_notice( esc_html( $notice[1] ), 'success' === $notice[0] ? 'success' : 'error' );
		}
		$list    = HelpNest_Client::signed( 'GET', '/api/site/v1/returns?customer_id=' . get_current_user_id() );
		$data    = ( ! is_wp_error( $list ) && 200 === $list['status'] && is_array( $list['body'] ) ) ? $list['body'] : array( 'returnDays' => 14, 'returns' => array() );
		$days    = (int) $data['returnDays'];
		$orders  = self::eligible_orders( get_current_user_id(), $days );
		$status  = array( 'inceleniyor' => __( 'İnceleniyor', 'helpnest' ), 'onaylandi' => __( 'Onaylandı', 'helpnest' ), 'reddedildi' => __( 'Reddedildi', 'helpnest' ), 'iade_edildi' => __( 'İade edildi', 'helpnest' ) );
		echo '<h3>' . esc_html__( 'Taleplerim', 'helpnest' ) . '</h3>';
		if ( empty( $data['returns'] ) ) {
			echo '<p>' . esc_html__( 'Henüz iade talebiniz yok.', 'helpnest' ) . '</p>';
		} else {
			echo '<table class="woocommerce-table shop_table helpnest-returns"><thead><tr><th>' . esc_html__( 'Sipariş', 'helpnest' ) . '</th><th>' . esc_html__( 'Ürün', 'helpnest' ) . '</th><th>' . esc_html__( 'Durum', 'helpnest' ) . '</th></tr></thead><tbody>';
			foreach ( $data['returns'] as $r ) {
				printf(
					'<tr><td>#%1$s</td><td>%2$s × %3$d</td><td>%4$s%5$s</td></tr>',
					esc_html( $r['orderNumber'] ), esc_html( $r['productName'] ), (int) $r['quantity'],
					esc_html( isset( $status[ $r['status'] ] ) ? $status[ $r['status'] ] : $r['status'] ),
					! empty( $r['autoApproved'] ) ? ' — ' . esc_html__( 'Yapay zekâ onayladı', 'helpnest' ) : ( '' !== $r['decisionReason'] ? ' — ' . esc_html( $r['decisionReason'] ) : '' )
				);
			}
			echo '</tbody></table>';
		}
		echo '<h3>' . esc_html__( 'Yeni iade talebi', 'helpnest' ) . '</h3>';
		/* translators: %d: iade süresi (gün) */
		echo '<p>' . esc_html( sprintf( __( 'Teslim edilmiş siparişler için %d gün içinde talep açabilirsiniz. Fotoğrafta bozulma net görünüyorsa talep hemen onaylanır; diğer talepleri mağaza inceler.', 'helpnest' ), $days ) ) . '</p>';
		if ( ! $orders ) {
			echo '<p>' . esc_html__( 'İade süresi içinde teslim edilmiş siparişiniz yok.', 'helpnest' ) . '</p>';
			return;
		}
		?>
		<form method="post" enctype="multipart/form-data" class="woocommerce-form helpnest-return-form">
			<?php wp_nonce_field( 'helpnest_return' ); ?>
			<input type="hidden" name="helpnest_return" value="1" />
			<p class="form-row form-row-wide"><label for="hn-line"><?php esc_html_e( 'Ürün', 'helpnest' ); ?></label>
				<select id="hn-line" name="line" required>
					<?php foreach ( $orders as $o ) : foreach ( $o->get_items() as $item_id => $item ) : ?>
						<option value="<?php echo esc_attr( $o->get_id() . ':' . $item_id ); ?>"><?php echo esc_html( '#' . $o->get_order_number() . ' · ' . $item->get_name() . ' (' . $item->get_quantity() . ')' ); ?></option>
					<?php endforeach; endforeach; ?>
				</select></p>
			<p class="form-row form-row-first"><label for="hn-qty"><?php esc_html_e( 'Miktar', 'helpnest' ); ?></label><input id="hn-qty" type="number" name="quantity" min="1" value="1" required /></p>
			<p class="form-row form-row-last"><label for="hn-reason"><?php esc_html_e( 'Neden', 'helpnest' ); ?></label>
				<select id="hn-reason" name="reason">
					<option value="curuk"><?php esc_html_e( 'Çürük', 'helpnest' ); ?></option><option value="ezik"><?php esc_html_e( 'Ezik', 'helpnest' ); ?></option>
					<option value="eksik"><?php esc_html_e( 'Eksik', 'helpnest' ); ?></option><option value="yanlis_urun"><?php esc_html_e( 'Yanlış ürün', 'helpnest' ); ?></option>
					<option value="diger"><?php esc_html_e( 'Diğer', 'helpnest' ); ?></option>
				</select></p>
			<p class="form-row form-row-wide"><label for="hn-desc"><?php esc_html_e( 'Açıklama', 'helpnest' ); ?></label><textarea id="hn-desc" name="description" rows="3" maxlength="1000"></textarea></p>
			<p class="form-row form-row-wide"><label for="hn-photos"><?php esc_html_e( 'Fotoğraflar (1–3, JPEG/PNG/WebP, en fazla 8 MB)', 'helpnest' ); ?></label><input id="hn-photos" type="file" name="photos[]" accept="image/jpeg,image/png,image/webp" multiple required /></p>
			<p><button type="submit" class="woocommerce-button button"><?php esc_html_e( 'Talebi gönder', 'helpnest' ); ?></button></p>
		</form>
		<?php
	}
}
