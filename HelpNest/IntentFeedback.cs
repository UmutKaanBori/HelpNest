using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>Eğitim verisine girecek metinden kişisel veriyi maskeler: e-posta, telefon, IBAN, kart, adres ve müşteri adı.</summary>
public static class PiiMasker
{
    const string AddressKey = @"(?i:mah(alle(si)?)?|mh|sok(ak|ağı)?|sk|cad(de(si)?)?|cd|bulvar(ı)?|blv|apt|apartman(ı)?|site(si)?)";

    static readonly (Regex Pattern, string Mask)[] Rules =
    [
        (new(@"[\w.+-]+@[\w-]+(\.[\w-]+)+", RegexOptions.Compiled), "[EPOSTA]"),
        (new(@"\bTR\s?\d{2}(\s?\d{4}){5}\s?\d{0,2}\b", RegexOptions.Compiled | RegexOptions.IgnoreCase), "[IBAN]"),
        (new(@"\b(?:\d[ -]?){13,19}\b", RegexOptions.Compiled), "[KART]"),
        (new(@"(\+90|0)?\s?\(?5\d{2}\)?[\s.-]?\d{3}[\s.-]?\d{2}[\s.-]?\d{2}\b", RegexOptions.Compiled), "[TELEFON]"),
        (new(@"\b\d{11}\b", RegexOptions.Compiled), "[TCKN]"),
        // Adres: anahtar kelimeden önceki en fazla iki kelime + sonrası (numara, ilçe, il) aynı cümle içinde.
        // Sonrası: büyük harfle başlayan yer adları, numaralar ve başka adres anahtar kelimeleri (en fazla 6 parça).
        (new(@"(\b[\p{L}\d]+\.?\s+){0,2}\b" + AddressKey + @"\b\.?((\s+|,\s*)(\p{Lu}\p{L}*\.?|\d+(/\d+)?|(?i:no|numara)\.?|" + AddressKey + @"\.?)){0,6}",
            RegexOptions.Compiled), " [ADRES] "),
        (new(@"\bno\s*:?\s*\d+(/\d+)?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase), "[ADRES]"),
    ];

    public static string Mask(string text, IEnumerable<string>? names = null)
    {
        string s = text;
        foreach (var (pattern, mask) in Rules) s = pattern.Replace(s, mask);
        foreach (var name in names ?? [])
            foreach (var part in name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length >= 3))
                s = Regex.Replace(s, $@"\b{Regex.Escape(part)}\b", "[AD]", RegexOptions.IgnoreCase);
        return Regex.Replace(s, @"\s{2,}", " ").Trim();
    }
}

/// <summary>
/// Temsilcinin "müşteri aslında ne istiyordu?" etiketi (veri çarkı). Mesaj kişisel veriden arındırılmış olarak saklanır;
/// ml/intent/export_feedback.py bu tabloyu yeni eğitim verisine çevirir. Değerlendirme test bölümüne asla karışmaz.
/// </summary>
public static class IntentFeedback
{
    public static readonly string[] Labels =
    [
        "greeting", "thanks", "product_price", "product_availability", "catalog_list", "order_status", "create_order", "cart_change",
        "cancel_order", "change_address", "create_return", "cancel_return", "policy_question", "balance", "human_request",
        "account_delete", "incident", "out_of_scope", "injection",
    ];

    public static void EnsureSchema(SqliteConnection db) => SchemaOnce.Run(db, "IntentFeedback", () =>
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS intent_feedback (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                store_id INTEGER NOT NULL,
                ticket_id TEXT NOT NULL,
                message_masked TEXT NOT NULL,
                label TEXT NOT NULL,
                labeled_by INTEGER NOT NULL,
                created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                UNIQUE(ticket_id)
            )
            """;
        cmd.ExecuteNonQuery();
    });

    /// <summary>Görüşmenin aktarıma yol açan müşteri mesajlarını maskeleyip etiketle kaydeder. Mağaza dışı görüşmede false.</summary>
    public static bool Record(SqliteConnection db, long storeId, string ticketId, string label, long labeledBy)
    {
        if (!Labels.Contains(label)) throw new StoreError(400, "Geçersiz niyet etiketi.");
        EnsureSchema(db);
        string? customer;
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT customer_name FROM tickets WHERE id=$t AND store_id=$s";
            c.Parameters.AddWithValue("$t", ticketId); c.Parameters.AddWithValue("$s", storeId);
            customer = c.ExecuteScalar() as string;
        }
        if (customer == null) return false;
        var messages = new List<string>();
        using (var c = db.CreateCommand())
        {
            // Temsilci devralmadan önceki son iki müşteri mesajı: modelin karar verdiği bağlam.
            c.CommandText = """
                SELECT message FROM ticket_messages
                WHERE ticket_id=$t AND sender='Müşteri'
                  AND id < COALESCE((SELECT min(id) FROM ticket_messages WHERE ticket_id=$t AND sender='Müşteri Temsilcisi'), 1e18)
                ORDER BY id DESC LIMIT 2
                """;
            c.Parameters.AddWithValue("$t", ticketId);
            using var r = c.ExecuteReader();
            while (r.Read()) messages.Add(r.GetString(0));
        }
        if (messages.Count == 0) throw new StoreError(409, "Görüşmede etiketlenecek müşteri mesajı yok.");
        messages.Reverse();
        string masked = PiiMasker.Mask(string.Join(" / ", messages), [customer]);
        using var ins = db.CreateCommand();
        ins.CommandText = """
            INSERT INTO intent_feedback(store_id,ticket_id,message_masked,label,labeled_by) VALUES($s,$t,$m,$l,$u)
            ON CONFLICT(ticket_id) DO UPDATE SET label=excluded.label, message_masked=excluded.message_masked,
                labeled_by=excluded.labeled_by, created_at=CURRENT_TIMESTAMP
            """;
        ins.Parameters.AddWithValue("$s", storeId); ins.Parameters.AddWithValue("$t", ticketId);
        ins.Parameters.AddWithValue("$m", masked); ins.Parameters.AddWithValue("$l", label); ins.Parameters.AddWithValue("$u", labeledBy);
        ins.ExecuteNonQuery();
        return true;
    }
}
