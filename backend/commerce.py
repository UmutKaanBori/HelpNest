import os
import secrets
import subprocess
import time
from contextlib import asynccontextmanager
from pathlib import Path

import requests
from fastapi import HTTPException
from .database import DB

ROOT = Path(__file__).resolve().parents[1]
KEY = secrets.token_urlsafe(32)
URL = "http://127.0.0.1:" + os.getenv("MANAV_COMMERCE_PORT", "5087")

@asynccontextmanager
async def lifespan(app):
    dll = ROOT / "Commerce/bin/Debug/net11.0/Commerce.dll"
    if not dll.exists():
        subprocess.run(["dotnet","build",str(ROOT / "Commerce/Commerce.csproj")],check=True)
    proc = subprocess.Popen(["dotnet",str(dll),"--urls",URL], env=dict(os.environ, MANAV_SERVICE_KEY=KEY, MANAV_DB=str(DB)))
    try:
        for _ in range(100):
            if proc.poll() is not None:
                raise RuntimeError("Cüzdan servisi başlatılamadı")
            try:
                if requests.post(URL+"/islem/balance",json={"uid":-1},headers={"X-Service-Key":KEY},timeout=1).status_code==404:
                    break
            except requests.ConnectionError:
                pass
            time.sleep(.1)
        else:
            raise RuntimeError("Cüzdan servisi zaman aşımı")
        yield
    finally:
        if proc.poll() is None:
            proc.terminate()
        proc.wait()

def call(action, **data):
    try:
        r=requests.post(URL+"/islem/"+action,json=data,headers={"X-Service-Key":KEY},timeout=20)
    except requests.RequestException as exc:
        raise HTTPException(503,"İşlem servisine ulaşılamadı.") from exc
    if not r.ok:
        detail = r.json().get("detail") if r.content and "json" in r.headers.get("content-type","") else None
        raise HTTPException(r.status_code,detail or "İşlem gerçekleştirilemedi.")
    return r.json()
