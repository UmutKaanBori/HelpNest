import base64
import json
import secrets
import time
from urllib.parse import urlparse

from fastapi import APIRouter, HTTPException, Request
from fastapi.responses import HTMLResponse
from webauthn import (
    generate_authentication_options,
    generate_registration_options,
    options_to_json,
    verify_authentication_response,
    verify_registration_response,
)
from webauthn.helpers.structs import (
    AuthenticatorSelectionCriteria,
    PublicKeyCredentialDescriptor,
    ResidentKeyRequirement,
    UserVerificationRequirement,
)

from .auth import create_session
from .database import baglan, kullanici_getir, simdi

router = APIRouter()
pending: dict[str, tuple] = {}
PENDING_TTL_SECONDS = 180


def _ensure_passkeys_schema() -> None:
    """Create or safely migrate the passkeys table to support multiple passkeys per user."""
    with baglan() as db:
        cols = [r[1] for r in db.execute("PRAGMA table_info(passkeys)").fetchall()]
        if not cols:
            db.execute(
                """
                CREATE TABLE passkeys (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    uid INTEGER NOT NULL,
                    credential BLOB UNIQUE NOT NULL,
                    pub BLOB NOT NULL,
                    counter INTEGER NOT NULL DEFAULT 0,
                    label TEXT NOT NULL DEFAULT 'Yüz Doğrulama / Passkey',
                    user_verified INTEGER NOT NULL DEFAULT 1,
                    created_at TEXT NOT NULL DEFAULT ''
                )
                """
            )
            db.commit()
            return
        if "id" not in cols:
            db.executescript(
                """
                CREATE TABLE passkeys_new (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    uid INTEGER NOT NULL,
                    credential BLOB UNIQUE NOT NULL,
                    pub BLOB NOT NULL,
                    counter INTEGER NOT NULL DEFAULT 0,
                    label TEXT NOT NULL DEFAULT 'Yüz Doğrulama / Passkey',
                    user_verified INTEGER NOT NULL DEFAULT 1,
                    created_at TEXT NOT NULL DEFAULT ''
                );
                INSERT INTO passkeys_new (uid, credential, pub, counter)
                SELECT uid, credential, pub, counter FROM passkeys;
                DROP TABLE passkeys;
                ALTER TABLE passkeys_new RENAME TO passkeys;
                """
            )
            db.commit()


_ensure_passkeys_schema()


def _resolve_origin(request: Request) -> tuple[str, str]:
    """Validate and return (origin, rp_id) for localhost WebAuthn requests."""
    raw_origin = request.headers.get("origin") or str(request.base_url).rstrip("/")
    parsed = urlparse(raw_origin)
    host = (parsed.hostname or "").lower()
    if host != "localhost":
        raise HTTPException(
            400,
            "WebAuthn yüz doğrulaması için uygulamayı http://localhost:8000 adresinden açın.",
        )
    port_part = f":{parsed.port}" if parsed.port else ""
    origin = f"{parsed.scheme}://{host}{port_part}"
    return origin, "localhost"


def _decode_cred_id(cred_id_b64: str) -> bytes:
    padded = cred_id_b64 + "=" * (-len(cred_id_b64) % 4)
    return base64.urlsafe_b64decode(padded.encode("ascii"))


def _prune_pending() -> None:
    now = time.monotonic()
    expired = [k for k, v in pending.items() if now > v[0]]
    for k in expired:
        pending.pop(k, None)


# ---------- Modern in-app Passkey / Face Verification endpoints ----------

@router.get("/passkey/liste")
def list_passkeys(request: Request):
    user = request.state.user
    with baglan() as db:
        rows = db.execute(
            "SELECT id, label, user_verified, created_at FROM passkeys WHERE uid=? ORDER BY id DESC",
            (user["id"],),
        ).fetchall()
    return [dict(r) for r in rows]


@router.delete("/passkey/{passkey_id}")
def delete_passkey(passkey_id: int, request: Request):
    user = request.state.user
    with baglan() as db:
        cur = db.execute(
            "DELETE FROM passkeys WHERE id=? AND uid=?",
            (passkey_id, user["id"]),
        )
        db.commit()
    if cur.rowcount == 0:
        raise HTTPException(404, "Passkey bulunamadı.")
    return {"ok": True}


@router.post("/passkey/kayit/baslat")
def start_registration(request: Request):
    _prune_pending()
    user = request.state.user
    origin, rp_id = _resolve_origin(request)
    with baglan() as db:
        existing = db.execute(
            "SELECT credential FROM passkeys WHERE uid=?",
            (user["id"],),
        ).fetchall()
    exclude = [PublicKeyCredentialDescriptor(id=r["credential"]) for r in existing]
    options = generate_registration_options(
        rp_id=rp_id,
        rp_name="Taze Manav",
        user_id=str(user["id"]).encode(),
        user_name=user.get("email") or user["ad"],
        user_display_name=user["ad"],
        exclude_credentials=exclude,
        authenticator_selection=AuthenticatorSelectionCriteria(
            resident_key=ResidentKeyRequirement.REQUIRED,
            require_resident_key=True,
            user_verification=UserVerificationRequirement.REQUIRED,
        ),
    )
    ticket = secrets.token_urlsafe(32)
    pending[ticket] = (
        time.monotonic() + PENDING_TTL_SECONDS,
        "reg",
        user["id"],
        options.challenge,
        origin,
        rp_id,
    )
    return {"ticket": ticket, "options": json.loads(options_to_json(options))}


@router.post("/passkey/kayit/tamamla")
def finish_registration(body: dict, request: Request):
    origin, rp_id = _resolve_origin(request)
    user = request.state.user
    item = pending.pop(body.get("ticket", ""), None)
    if not item or time.monotonic() > item[0] or item[1] != "reg" or item[2] != user["id"]:
        raise HTTPException(400, "Kayıt oturumunun süresi doldu veya geçersiz.")
    _, _, _, challenge, expected_origin, expected_rp = item
    if origin != expected_origin:
        raise HTTPException(403, "Origin uyuşmazlığı.")
    label = str(body.get("label") or "Yüz Doğrulama / Passkey").strip()[:60] or "Yüz Doğrulama / Passkey"
    try:
        result = verify_registration_response(
            credential=body["credential"],
            expected_challenge=challenge,
            expected_origin=expected_origin,
            expected_rp_id=expected_rp,
            require_user_verification=True,
        )
    except Exception as exc:
        raise HTTPException(403, "Yüz doğrulama / Passkey kaydı doğrulanamadı.") from exc

    with baglan() as db:
        cur = db.execute(
            """
            INSERT INTO passkeys (uid, credential, pub, counter, label, user_verified, created_at)
            VALUES (?,?,?,?,?,?,?)
            """,
            (
                user["id"],
                result.credential_id,
                result.credential_public_key,
                result.sign_count,
                label,
                1 if result.user_verified else 0,
                simdi(),
            ),
        )
        db.commit()
        new_id = cur.lastrowid

    user["passkey"] = True
    user["auth_method"] = "passkey_uv"
    return {"ok": True, "id": new_id, "label": label, "user_verified": bool(result.user_verified)}


@router.post("/passkey/giris/baslat")
def start_passkey_login(request: Request, body: dict | None = None):
    _prune_pending()
    origin, rp_id = _resolve_origin(request)
    email = str((body or {}).get("email") or "").strip().lower()
    allow_credentials = None
    if email:
        with baglan() as db:
            rows = db.execute(
                """
                SELECT p.credential
                FROM passkeys p
                JOIN kullanicilar k ON k.id = p.uid
                WHERE k.email = ?
                """,
                (email,),
            ).fetchall()
        if not rows:
            raise HTTPException(404, "Bu hesap için kayıtlı bir passkey / yüz doğrulaması bulunamadı.")
        allow_credentials = [PublicKeyCredentialDescriptor(id=r["credential"]) for r in rows]

    options = generate_authentication_options(
        rp_id=rp_id,
        allow_credentials=allow_credentials,
        user_verification=UserVerificationRequirement.REQUIRED,
    )
    ticket = secrets.token_urlsafe(32)
    pending[ticket] = (
        time.monotonic() + PENDING_TTL_SECONDS,
        "login",
        None,
        options.challenge,
        origin,
        rp_id,
    )
    return {"ticket": ticket, "options": json.loads(options_to_json(options))}


@router.post("/passkey/giris/tamamla")
def finish_passkey_login(body: dict, request: Request):
    origin, _ = _resolve_origin(request)
    item = pending.pop(body.get("ticket", ""), None)
    if not item or time.monotonic() > item[0] or item[1] != "login":
        raise HTTPException(400, "Doğrulama süresi doldu veya geçersiz.")
    _, _, _, challenge, expected_origin, expected_rp = item
    if origin != expected_origin:
        raise HTTPException(403, "Origin uyuşmazlığı.")

    cred = body.get("credential") or {}
    raw_id_b64 = cred.get("rawId") or cred.get("id")
    if not raw_id_b64:
        raise HTTPException(400, "Geçersiz passkey yanıtı.")

    try:
        cred_bytes = _decode_cred_id(raw_id_b64)
    except Exception as exc:
        raise HTTPException(400, "Geçersiz kimlik bilgisi biçimi.") from exc

    with baglan() as db:
        row = db.execute(
            "SELECT * FROM passkeys WHERE credential=?",
            (cred_bytes,),
        ).fetchone()
        if not row:
            raise HTTPException(401, "Kayıtlı passkey bulunamadı.")
        try:
            result = verify_authentication_response(
                credential=cred,
                expected_challenge=challenge,
                expected_origin=expected_origin,
                expected_rp_id=expected_rp,
                credential_public_key=row["pub"],
                credential_current_sign_count=row["counter"],
                require_user_verification=True,
            )
        except Exception as exc:
            raise HTTPException(403, "Yüz doğrulama / Passkey imzası doğrulanamadı.") from exc
        db.execute(
            "UPDATE passkeys SET counter=? WHERE id=?",
            (result.new_sign_count, row["id"]),
        )
        db.commit()

    user = kullanici_getir(row["uid"])
    if not user:
        raise HTTPException(404, "Kullanıcı bulunamadı.")
    return create_session(user, passkey=True, auth_method="passkey_uv")


# ---------- Legacy compatibility endpoints (for Streamlit fallback) ----------

@router.post("/anahtar/baslat")
def begin_legacy(request: Request):
    _prune_pending()
    user = request.state.user
    if user["rol"] != "admin":
        raise HTTPException(403)
    with baglan() as db:
        rows = db.execute("SELECT * FROM passkeys WHERE uid=?", (user["id"],)).fetchall()
    mode = "get" if rows else "create"
    if rows:
        options = generate_authentication_options(
            rp_id="localhost",
            allow_credentials=[PublicKeyCredentialDescriptor(id=r["credential"]) for r in rows],
            user_verification=UserVerificationRequirement.REQUIRED,
        )
    else:
        options = generate_registration_options(
            rp_id="localhost",
            rp_name="Taze Manav",
            user_id=str(user["id"]).encode(),
            user_name=user.get("email") or user["ad"],
            user_display_name=user["ad"],
            authenticator_selection=AuthenticatorSelectionCriteria(
                resident_key=ResidentKeyRequirement.REQUIRED,
                require_resident_key=True,
                user_verification=UserVerificationRequirement.REQUIRED,
            ),
        )
    ticket = secrets.token_urlsafe(32)
    pending[ticket] = (time.monotonic() + PENDING_TTL_SECONDS, "legacy", user, mode, options.challenge)
    return {"ticket": ticket, "mode": mode, "options": json.loads(options_to_json(options))}


@router.get("/passkey", response_class=HTMLResponse)
def page_legacy():
    return """<meta charset=utf-8><title>Yönetici Doğrulama</title>
    <style>body{font:16px system-ui;max-width:460px;margin:60px auto;padding:20px;background:#0f172a;color:#f8fafc}
    button{padding:12px 20px;border-radius:10px;border:0;background:#10b981;color:#fff;font-weight:600;cursor:pointer}</style>
    <h2>Yüz Doğrulama / Passkey</h2>
    <p>Cihazınızdaki yüz tanıma veya biyometrik doğrulama ile devam edin.</p>
    <button id=b>Passkey ile Doğrula</button><p id=m></p><script>
    const payload=JSON.parse(decodeURIComponent(location.hash.slice(1)));history.replaceState(null,'','/passkey');
    b.onclick=async()=>{try{const {mode,options,ticket}=payload;
    const publicKey=mode==='create'?PublicKeyCredential.parseCreationOptionsFromJSON(options):PublicKeyCredential.parseRequestOptionsFromJSON(options);
    const credential=await navigator.credentials[mode]({publicKey});
    const r=await fetch('/widget/passkey-finish',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({ticket,credential:credential.toJSON()})});
    m.textContent=r.ok?'Doğrulandı. Mağazaya dönebilirsiniz.':'Doğrulama başarısız.'}catch(e){m.textContent=e.message}}</script>"""


@router.post("/widget/passkey-finish")
def finish_legacy(body: dict, request: Request):
    origin, rp_id = _resolve_origin(request)
    item = pending.pop(body.get("ticket", ""), None)
    if not item or time.monotonic() > item[0] or item[1] != "legacy":
        raise HTTPException(400, "Süre doldu.")
    _, _, user, mode, challenge = item
    params = dict(
        credential=body["credential"],
        expected_challenge=challenge,
        expected_origin=origin,
        expected_rp_id=rp_id,
        require_user_verification=True,
    )
    try:
        with baglan() as db:
            if mode == "create":
                result = verify_registration_response(**params)
                db.execute(
                    "INSERT INTO passkeys (uid, credential, pub, counter, label, user_verified, created_at) VALUES (?,?,?,?,?,?,?)",
                    (user["id"], result.credential_id, result.credential_public_key, result.sign_count, "Yönetici Passkey", 1, simdi()),
                )
            else:
                cred_bytes = _decode_cred_id(body["credential"].get("rawId") or body["credential"].get("id"))
                row = db.execute("SELECT * FROM passkeys WHERE uid=? AND credential=?", (user["id"], cred_bytes)).fetchone()
                if not row:
                    raise ValueError("Passkey bulunamadı")
                result = verify_authentication_response(
                    **params,
                    credential_public_key=row["pub"],
                    credential_current_sign_count=row["counter"],
                )
                db.execute("UPDATE passkeys SET counter=? WHERE id=?", (result.new_sign_count, row["id"]))
            db.commit()
    except Exception as exc:
        raise HTTPException(403, "Passkey doğrulanamadı.") from exc
    user["passkey"] = True
    user["auth_method"] = "passkey_uv"
    return {"ok": True}
