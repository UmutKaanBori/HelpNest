using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

public static partial class StoreApi
{
    private static readonly CultureInfo TrCulture = new("tr-TR");

    private static void EnsureHelpNestSchema(string helpnestDbPath)
    {
        using var hnConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = helpnestDbPath }.ToString());
        hnConn.Open();
        PdfKnowledgeService.EnsureSchema(hnConn);

        bool hasTicketsTable = false;
        using (var chk = hnConn.CreateCommand())
        {
            chk.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tickets'";
            hasTicketsTable = Convert.ToInt32(chk.ExecuteScalar()) > 0;
        }
        if (!hasTicketsTable) return;

        bool hasContextCol = false;
        using (var info = hnConn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(tickets)";
            using var r = info.ExecuteReader();
            while (r.Read())
            {
                if (string.Equals(r.GetString(1), "context_summary", StringComparison.OrdinalIgnoreCase))
                    hasContextCol = true;
            }
        }
        if (!hasContextCol)
        {
            using var alter = hnConn.CreateCommand();
            alter.CommandText = "ALTER TABLE tickets ADD COLUMN context_summary TEXT NOT NULL DEFAULT ''";
            alter.ExecuteNonQuery();
        }
        // Sources and quick replies of an assistant message (JSON), shown under the bubble.
        bool hasMetaCol = false;
        using (var info = hnConn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(ticket_messages)";
            using var reader = info.ExecuteReader();
            while (reader.Read()) if (reader.GetString(1) == "meta") hasMetaCol = true;
        }
        if (!hasMetaCol)
        {
            using var alter = hnConn.CreateCommand();
            alter.CommandText = "ALTER TABLE ticket_messages ADD COLUMN meta TEXT";
            alter.ExecuteNonQuery();
        }
    }

    private static string BuildCustomerContextSummary(StoreDb db, long uid, long store, string reason, string latestDetail)
    {
        var userRows = db.Rows("SELECT ad, email, adres FROM kullanicilar WHERE id=$p0", uid);
        string userInfo = userRows.Count == 1
            ? $"{userRows[0]["ad"]} ({userRows[0]["email"]})"
            : $"Müşteri #{uid}";
        string addressInfo = userRows.Count == 1 && !string.IsNullOrWhiteSpace(Convert.ToString(userRows[0]["adres"]))
            ? Convert.ToString(userRows[0]["adres"])!
            : "Kayıtlı adres yok";
        long balanceKurus = CommerceTools.Balance(db, uid);

        var recentOrders = db.Rows(
            "SELECT id, durum, toplam_kurus, tarih FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 ORDER BY id DESC LIMIT 3",
            uid, store
        );
        string orderSummary = recentOrders.Count > 0
            ? string.Join(", ", recentOrders.Select(o => $"#{o["id"]} ({o["durum"]}, {CommerceTools.Tl(Convert.ToInt64(o["toplam_kurus"]))} TL)"))
            : "Sipariş yok";

        var recentReturns = db.Rows(
            """
            SELECT i.id, u.ad AS urun_ad, i.karar, i.guven
            FROM iadeler i
            JOIN siparis_kalemleri k ON k.id = i.kalem_id
            JOIN siparisler s ON s.id = k.siparis_id
            JOIN urunler u ON u.id = k.urun_id
            WHERE s.kullanici_id=$p0 AND s.store_id=$p1
            ORDER BY i.id DESC LIMIT 3
            """,
            uid, store
        );
        string returnSummary = recentReturns.Count > 0
            ? string.Join(", ", recentReturns.Select(r => $"İade #{r["id"]} ({r["urun_ad"]}, {r["karar"]}, Güven %{Math.Round(Convert.ToDouble(r["guven"]) * 100)})"))
            : "İade talebi yok";

        string cleanDetail = latestDetail.Length > 240 ? latestDetail[..240] + "..." : latestDetail;
        return $"Müşteri: {userInfo} | Bakiye: {CommerceTools.Tl(balanceKurus)} TL | Adres: {addressInfo} | " +
               $"Son Siparişler: {orderSummary} | İadeler: {returnSummary} | " +
               $"Tetikleyen Mesaj/İşlem: \"{cleanDetail}\" | Aktarım Nedeni: {reason}";
    }

    public static void Map(WebApplication app, string root, string helpnest, Func<HttpRequest, long?> ownerStore, IProductAnalyzer? analyzer = null, ILLMProvider? llmProvider = null)
        => new Routes(app, root, helpnest, ownerStore, analyzer, llmProvider).MapAll();

    private static async Task<object> ExecuteConnectorToolAsync(
        StoreConnectorResolver resolver,
        StoreDb db,
        long storeId,
        long customerId,
        string toolName,
        JsonElement body,
        string idempotencyKey,
        CancellationToken ct)
    {
        var connInfo = resolver.GetConnectionInfo(storeId);
        if (!connInfo.AllowedTools.Contains(toolName, StringComparer.OrdinalIgnoreCase))
            throw new StoreError(403, $"'{toolName}' aracı bu mağaza bağlantısı için etkin değil.");

        var connector = resolver.Resolve(storeId);
        string idem = string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey.Trim();

        long ReadLong(string key) =>
            body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var n) ? n : 0;
        int ReadInt(string key, int defVal) =>
            body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : defVal;

        return toolName switch
        {
            "account" => await connector.VerifyCustomerAsync(storeId, customerId, null, ct),
            "orders" => await connector.GetOrdersAsync(storeId, customerId, ct),
            "get_order_items" => await connector.GetOrderItemsAsync(storeId, customerId, ReadLong("orderId"), ct),
            "returns" => Task.FromResult<object>(CommerceTools.Execute(db, customerId, "returns", body, idem)).GetAwaiter().GetResult(),
            "search_products" => await connector.SearchProductsAsync(storeId, CommerceTools.S(body, "query"), ReadInt("limit", 20), ct),
            "get_product_stock" => await connector.GetProductStockAsync(storeId, ReadLong("productId"), ct),
            "get_eligible_campaigns" => await connector.GetEligibleCampaignsAsync(storeId, customerId, string.IsNullOrWhiteSpace(CommerceTools.S(body, "context")) ? "general" : CommerceTools.S(body, "context"), ct),
            "quote_order" => await connector.QuoteOrderAsync(storeId, customerId, body, ct),
            "create_order" => await connector.CreateOrderAsync(storeId, customerId, body, idem, ct),
            "cancel_order" => await connector.CancelOrderAsync(storeId, customerId, body, idem, ct),
            "change_address" => await connector.ChangeAddressAsync(storeId, customerId, body, idem, ct),
            "create_return" => await connector.CreateReturnAsync(storeId, customerId, body, idem, ct),
            "cancel_return" => await connector.CancelReturnAsync(storeId, customerId, body, idem, ct),
            "request_account_deletion" => await connector.RequestAccountDeletionAsync(storeId, customerId, body, idem, ct),
            _ => throw new StoreError(404, $"Bilinmeyen araç: {toolName}")
        };
    }

    /// <summary>Bir sohbet turunda sistemin hangi niyete göre davrandığı. Yalnızca geliştirme ortamında yanıta eklenir.</summary>
    public sealed class TurnTrace
    {
        public string Intent { get; set; } = "";
        public string Source { get; set; } = "rule";
        public double? Confidence { get; set; }
        public bool Clarify { get; set; }
        public object? Candidates { get; set; }
        public object? Kb { get; set; }
    }

    private static bool TryAnswerStoreCatalogQuery(StoreDb db, string asciiQuery, out string answer)
    {
        answer = "";
        var products = db.Rows("SELECT ad, fiyat_kurus FROM urunler ORDER BY id");
        if (products.Count == 0) return false;

        var matchedProducts = products
            .Where(p =>
            {
                string pAscii = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(Convert.ToString(p["ad"]) ?? ""));
                return pAscii.Length >= 3 && asciiQuery.Contains(pAscii);
            })
            .ToList();

        bool asksPriceOrAvailability = Regex.IsMatch(asciiQuery, @"\b(fiyat|fiyati|kac tl|kac lira|ne kadar|urunler|urunleriniz|katalog|stokta|satiliyor mu|neler var)\b");
        if (matchedProducts.Count > 0 && asksPriceOrAvailability)
        {
            answer = "Mağaza ürün bilgisi: " + string.Join(", ", matchedProducts.Select(p => $"{p["ad"]}: {CommerceTools.Tl(Convert.ToInt64(p["fiyat_kurus"]))} TL")) + ".";
            return true;
        }

        if (Regex.IsMatch(asciiQuery, @"\b(hangi urunler|urunleriniz neler|urun listesi|urun fiyatlari|neler satiyorsunuz)\b"))
        {
            answer = "Mağazamızdaki güncel ürünler: " + string.Join(", ", products.Select(p => $"{p["ad"]} ({CommerceTools.Tl(Convert.ToInt64(p["fiyat_kurus"]))} TL)")) + ".";
            return true;
        }

        return false;
    }
}
