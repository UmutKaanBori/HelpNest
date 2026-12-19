using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>
/// Hizmetlerin EnsureSchema() çağrıları istek yollarında duruyor (tablo yoksa ilk kullanımda oluşsun diye).
/// Her çağrıda CREATE TABLE IF NOT EXISTS / PRAGMA table_info çalıştırmak yerine şema, veritabanı dosyası başına
/// süreç ömründe bir kez kurulur. Bellek içi veritabanlarında her seferinde çalışır (her bağlantı ayrı bir veritabanıdır).
/// Kurulum hata verirse işaretlenmez; sonraki çağrı yeniden dener.
/// </summary>
public static class SchemaOnce
{
    static readonly ConcurrentDictionary<string, object> Locks = new();
    static readonly ConcurrentDictionary<string, bool> Done = new();

    public static void Run(StoreDb db, string name, Action create) =>
        Run(Key(db.Connection.DataSource) is { } main && Key(db.HelpnestFile) is { } hn ? name + "|" + main + "|" + hn : null, create);

    public static void Run(SqliteConnection db, string name, Action create) =>
        Run(Key(db.DataSource) is { } file ? name + "|" + file : null, create);

    static void Run(string? key, Action create)
    {
        if (key == null) { create(); return; }
        if (Done.ContainsKey(key)) return;
        lock (Locks.GetOrAdd(key, _ => new object()))
        {
            if (Done.ContainsKey(key)) return;
            create();
            Done[key] = true;
        }
    }

    static string? Key(string? dataSource)
    {
        if (string.IsNullOrWhiteSpace(dataSource) || dataSource == ":memory:" || dataSource.Contains("mode=memory", StringComparison.OrdinalIgnoreCase)) return null;
        try { return Path.GetFullPath(dataSource); } catch { return dataSource; }
    }
}
