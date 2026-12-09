import secrets
import time

# In-memory session store: token -> (user_dict, expiry_monotonic)
sessions: dict[str, tuple[dict, float]] = {}
SESSION_TTL_SECONDS = 8 * 3600


def create_session(user: dict, *, passkey: bool = False, auth_method: str = "password") -> dict:
    """Create an authenticated session token for a user or admin."""
    token = secrets.token_urlsafe(32)
    session_user = {
        **user,
        "passkey": bool(passkey),
        "auth_method": auth_method,
    }
    sessions[token] = (session_user, time.monotonic() + SESSION_TTL_SECONDS)
    return {**session_user, "token": token}
