using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

// Ekip yönetimi: davet, davet kabulü, rol değişikliği, üyelikten çıkarma, oturum iptali.
sealed partial class HelpNestEndpoints
{
    void MapTeam()
    {
        app.MapPost("/api/team/invites", (JsonElement body, HttpRequest req) =>
        {
            var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
            string role = StrProp(body, "role");
            string token = Identity.CreateInvite(db, st.Value.StoreId, role, a.Value.UserId);
            // E-posta servisi seçilmediği için bağlantı panelde gösterilir (Prompt 11'de e-posta servisi kararı).
            return Results.Ok(new { inviteToken = token, inviteUrl = $"{req.Scheme}://{req.Host}/#davet={token}", role, expiresInDays = 7 });
        });
        app.MapPost("/api/auth/accept-invite", (JsonElement body) =>
        {
            string token = StrProp(body, "token"), fullName = StrProp(body, "fullName").Trim(), username = StrProp(body, "username").Trim().ToLowerInvariant(), password = StrProp(body, "password");
            if (fullName.Length < 2 || username.Length < 3 || password.Length < 8)
                return Results.BadRequest(new { detail = "Ad, kullanıcı adı (≥ 3) ve şifre (≥ 8) gerekli." });
            using var db = OpenDb();
            using var tx = db.BeginTransaction();
            long userId;
            using (var ins = db.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO users(full_name, username, password_hash, created_at) VALUES($f,$u,$p,$c); SELECT last_insert_rowid();";
                ins.Parameters.AddWithValue("$f", fullName); ins.Parameters.AddWithValue("$u", username);
                ins.Parameters.AddWithValue("$p", PasswordHasher.Hash(password)); ins.Parameters.AddWithValue("$c", NowStr());
                try { userId = Convert.ToInt64(ins.ExecuteScalar()); }
                catch (SqliteException) { return Results.Conflict(new { detail = "Bu kullanıcı adı kullanılıyor." }); }
            }
            try { Identity.AcceptInvite(db, token, userId); }
            catch (StoreError e) { tx.Rollback(); return Results.Json(new { detail = e.Message }, statusCode: e.Status); }
            tx.Commit();
            return Results.Ok(BuildUserSessionPayload(db, userId, "password"));
        });
        app.MapGet("/api/team/members", (HttpRequest req) =>
        {
            var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
            using var c = db.CreateCommand();
            c.CommandText = """
                SELECT u.id, u.full_name, u.username, m.role, m.created_at,
                  (SELECT count(*) FROM auth_sessions s WHERE s.user_id=u.id AND s.revoked_at IS NULL AND s.expires_at > datetime('now')) active_sessions,
                  EXISTS(SELECT 1 FROM user_totp t WHERE t.user_id=u.id AND t.enabled=1) totp
                FROM store_members m JOIN users u ON u.id=m.user_id WHERE m.store_id=$s ORDER BY m.created_at
                """;
            c.Parameters.AddWithValue("$s", st.Value.StoreId);
            using var r = c.ExecuteReader();
            var list = new List<object>();
            while (r.Read()) list.Add(new { userId = r.GetInt64(0), name = r.GetString(1), username = r.GetString(2), role = r.GetString(3), since = r.GetString(4), activeSessions = r.GetInt64(5), totp = r.GetInt64(6) == 1 });
            return Results.Ok(list);
        });
        IResult? MemberGuard(SqliteConnection db, long storeId, long targetUser, out string currentRole)
        {
            currentRole = "";
            using var c = db.CreateCommand();
            c.CommandText = "SELECT role FROM store_members WHERE store_id=$s AND user_id=$u";
            c.Parameters.AddWithValue("$s", storeId); c.Parameters.AddWithValue("$u", targetUser);
            if (c.ExecuteScalar() is not string role) return Results.NotFound(new { detail = "Üye bulunamadı." });
            currentRole = role;
            return null;
        }
        long OwnerCount(SqliteConnection db, long storeId)
        {
            using var c = db.CreateCommand();
            c.CommandText = "SELECT count(*) FROM store_members WHERE store_id=$s AND role='owner'";
            c.Parameters.AddWithValue("$s", storeId);
            return (long)c.ExecuteScalar()!;
        }
        app.MapPut("/api/team/members/{userId:long}", (long userId, JsonElement body, HttpRequest req) =>
        {
            var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
            if (MemberGuard(db, st.Value.StoreId, userId, out var current) is { } miss) return miss;
            string role = StrProp(body, "role");
            if (Identity.Rank(role) < 0) return Results.BadRequest(new { detail = "Geçersiz rol." });
            if (current == "owner" && role != "owner" && OwnerCount(db, st.Value.StoreId) <= 1) return Results.Conflict(new { detail = "Mağazanın en az bir sahibi kalmalı." });
            using var c = db.CreateCommand();
            c.CommandText = "UPDATE store_members SET role=$r WHERE store_id=$s AND user_id=$u";
            c.Parameters.AddWithValue("$r", role); c.Parameters.AddWithValue("$s", st.Value.StoreId); c.Parameters.AddWithValue("$u", userId);
            c.ExecuteNonQuery();
            return Results.Ok(new { ok = true });
        });
        app.MapDelete("/api/team/members/{userId:long}", (long userId, HttpRequest req) =>
        {
            var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
            if (MemberGuard(db, st.Value.StoreId, userId, out var current) is { } miss) return miss;
            if (current == "owner" && OwnerCount(db, st.Value.StoreId) <= 1) return Results.Conflict(new { detail = "Mağazanın en az bir sahibi kalmalı." });
            using var c = db.CreateCommand();
            c.CommandText = "DELETE FROM store_members WHERE store_id=$s AND user_id=$u";
            c.Parameters.AddWithValue("$s", st.Value.StoreId); c.Parameters.AddWithValue("$u", userId);
            c.ExecuteNonQuery();
            Identity.RevokeAll(db, userId);
            return Results.Ok(new { ok = true });
        });
        app.MapPost("/api/team/members/{userId:long}/revoke-sessions", (long userId, HttpRequest req) =>
        {
            var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
            if (MemberGuard(db, st.Value.StoreId, userId, out _) is { } miss) return miss;
            return Results.Ok(new { revoked = Identity.RevokeAll(db, userId) });
        });
    }
}
