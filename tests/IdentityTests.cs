using HelpNestApp;
using Microsoft.Data.Sqlite;

/// <summary>Kimlik birimi testleri (Prompt 08). Uçtan uca rol ve izolasyon denetimleri tests/IsolationTests.cs'te.</summary>
static class IdentityTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        string file = Path.Combine(root, ".test-runs", "identity-" + Guid.NewGuid().ToString("N")[..8] + ".db");
        string token;
        using (var db = new SqliteConnection($"Data Source={file}"))
        {
            db.Open();
            using (var c = db.CreateCommand())
            {
                c.CommandText = """
                    CREATE TABLE users(id INTEGER PRIMARY KEY, full_name TEXT, username TEXT, password_hash TEXT, created_at TEXT);
                    CREATE TABLE stores(id INTEGER PRIMARY KEY, owner_id INTEGER, store_name TEXT, widget_key TEXT);
                    INSERT INTO users VALUES(1,'Sahip','sahip','x',''),(2,'Davetli','davetli','x','');
                    INSERT INTO stores VALUES(10,1,'Mağaza','HN-1');
                    """;
                c.ExecuteNonQuery();
            }
            Identity.EnsureSchema(db);
            check(Identity.MembershipOf(db, 1) is { Role: "owner", StoreId: 10 }, "existing store owners are migrated to store_members as owner");
            token = Identity.CreateSession(db, 1, "password", "test");
            string? hours = Environment.GetEnvironmentVariable("HELPNEST_SESSION_HOURS");
            Environment.SetEnvironmentVariable("HELPNEST_SESSION_HOURS", null);
            bool defaultHours = Identity.SessionLifetime == TimeSpan.FromHours(12);
            Environment.SetEnvironmentVariable("HELPNEST_SESSION_HOURS", "8760");
            bool demoHours = Identity.SessionLifetime == TimeSpan.FromDays(365);
            Environment.SetEnvironmentVariable("HELPNEST_SESSION_HOURS", hours);
            check(defaultHours && demoHours, "panel sessions last 12 hours by default and follow HELPNEST_SESSION_HOURS");
            using var raw = db.CreateCommand();
            raw.CommandText = "SELECT count(*) FROM auth_sessions WHERE token_hash=$h"; raw.Parameters.AddWithValue("$h", token);
            check((long)raw.ExecuteScalar()! == 0, "session tokens are stored only as SHA-256 hashes");
            string invite = Identity.CreateInvite(db, 10, "agent", 1);
            var accepted = Identity.AcceptInvite(db, invite, 2);
            check(accepted.Role == "agent" && Identity.MembershipOf(db, 2)?.Role == "agent", "invite grants the invited role");
            try { Identity.AcceptInvite(db, invite, 2); check(false, "invite reuse"); }
            catch (StoreError e) { check(e.Status == 410, "an invite can be used only once"); }
        }
        SqliteConnection.ClearAllPools();
        using (var db2 = new SqliteConnection($"Data Source={file}"))
        {
            db2.Open();
            check(Identity.Validate(db2, token)?.UserId == 1, "session survives a new process/connection (persistent store)");
            Identity.RevokeAll(db2, 1);
            check(Identity.Validate(db2, token) == null, "revoked sessions are rejected");
        }
        SqliteConnection.ClearAllPools();
        // RFC 6238 ek B test vektörü (SHA-1, "12345678901234567890"): T=59 → 94287082 → 6 hane 287082
        check(Identity.TotpCode("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", 59 / 30) == "287082", "TOTP matches the RFC 6238 test vector");
        var secret = Identity.NewTotpSecret();
        check(Identity.VerifyTotp(secret, Identity.TotpCode(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30)) && !Identity.VerifyTotp(secret, "000000x"), "TOTP verification accepts the current code only");
        var throttle = new LoginThrottle();
        for (int i = 0; i < 4; i++) throttle.Fail("u:x");
        bool openAfter4 = throttle.Blocked("u:x") == null;
        throttle.Fail("u:x");
        check(openAfter4 && throttle.Blocked("u:x") != null, "login is delayed after the fifth failed attempt");
        check(RolePolicy.Required("GET", "/api/inbox") == "viewer" && RolePolicy.Required("POST", "/api/tickets/x/reply") == "agent"
              && RolePolicy.Required("PUT", "/api/commerce/policy") == "owner" && RolePolicy.Required("POST", "/api/yeni-bir-uc-nokta") == "owner",
            "role policy: reads for viewers, replies for agents, settings and unknown writes for owners");
    }
}
