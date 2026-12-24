#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
2026-12-23 (ТЗ «Докачка модулей Маркетплейса», этап 0): упаковка и подпись пакета модуля Маркетплейса.

Пакет — zip:
  manifest.json  — модуль, версия, kind, platforms, engine_level, min/max_app_version, значок, название и описание на 5 языках,
                   список ВСЕХ файлов с sha256 и размером;
  manifest.sig   — подпись ECDSA P-256 / SHA-256 над «nurcrm-manifest-v1\n» + байты manifest.json (DER, base64 одной строкой; префикс — с 24.12.2026);
  остальные файлы — только данные (json, svg, png, webp, gif, jpg, txt, md).
Касса проверяет подпись манифеста, потом sha256 каждого файла — до установки (ModulePackageVerifier).

Закрытый ключ передаётся ТОЛЬКО путём (--key); скрипт его не печатает, не копирует и не кладёт в пакет.
Подписывает через openssl (есть в Git для Windows), без новых зависимостей Python.

Пример (из корня репозитория):
  python tools/release/pack_module.py C:/Users/User/NurMarket-test/modules-sample/meat_counter-src ^
      --key C:/Users/User/Documents/NurMarket-keys/modules-signing/modules-signing-private.pem ^
      --out C:/Users/User/NurMarket-test/modules-sample --catalog C:/Users/User/NurMarket-test/modules-sample/modules-catalog.json

Мета пакета — файл module.json в папке источника (в пакет не попадает) и/или ключи командной строки:
  {"module": "meat_counter", "package_id": "meat_counter.content", "version": "1.0.0", "kind": "content",
   "engine_level": 1, "platforms": ["win","linux","android"], "min_app_version": "1.18.15", "max_app_version": null,
   "icon": "icon.svg", "paid": false, "title": {5 языков}, "description": {5 языков}}
Нет title/description в module.json — берутся из card.json (поля title и description).
Отказ без: значка, названия и описания на 5 языках, min_app_version, engine_level.
"""
import argparse
import base64
import datetime as dt
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

LANGS = ["ru", "ky", "en", "tr", "uz"]
ALLOWED_EXT = {".json", ".svg", ".png", ".webp", ".gif", ".jpg", ".jpeg", ".txt", ".md"}
DATA_KINDS = {"content", "data", "rules", "report", "print"}
MAX_ZIP = 20 * 1024 * 1024
MAX_FILE = 32 * 1024 * 1024
MAX_UNPACKED = 64 * 1024 * 1024
MAX_FILES = 512
SIG_ALG = "ECDSA-P256-SHA256-DER"
# 2026-12-24 (аудит №8, п. 4): назначение подписи — префикс перед подписываемыми байтами (как ModuleSigningKeys в кассе):
# подпись манифеста нельзя выдать за подпись каталога или списка отзыва и наоборот.
MANIFEST_DOMAIN = b"nurcrm-manifest-v1\n"
CATALOG_DOMAIN = b"nurcrm-catalog-v1\n"
REVOCATION_DOMAIN = b"nurcrm-key-revocation-v1\n"
CATALOG_DAYS = 30  # срок запасного каталога по умолчанию (касса не примет каталог после expires_at)
FIXED_TIME = (2026, 1, 1, 0, 0, 0)  # одинаковое время в zip — повторная сборка даёт тот же набор байт файлов
DEFAULT_URL = "https://app.nurcrm.kg/api/main/marketplace/modules/packages/{package_id}-{version}/download/"


def fail(msg):
    print("ОТКАЗ: " + msg, file=sys.stderr)
    sys.exit(2)


def find_openssl():
    for cand in [shutil.which("openssl"),
                 r"C:\Program Files\Git\usr\bin\openssl.exe",
                 r"C:\Program Files\Git\mingw64\bin\openssl.exe"]:
        if cand and os.path.isfile(cand):
            return cand
    fail("не найден openssl (поставьте Git для Windows или добавьте openssl в PATH)")


def run(args, **kw):
    # Вывод openssl не печатаем целиком: там может быть путь к ключу; печатаем только код ошибки.
    p = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.PIPE, **kw)
    if p.returncode != 0:
        fail(f"openssl завершился с кодом {p.returncode}")
    return p.stdout


def ver_ok(v):
    return isinstance(v, str) and re.fullmatch(r"\d{1,5}\.\d{1,5}\.\d{1,5}", v) is not None


def text5_ok(t):
    return isinstance(t, dict) and all(isinstance(t.get(l), str) and t.get(l).strip() for l in LANGS)


def safe_rel(path):
    if not path or len(path) > 200 or path.startswith("/") or "\\" in path or ":" in path or path.endswith("/"):
        return False
    if any(ord(c) < 32 or c in '*?"<>|' for c in path):
        return False
    segs = path.split("/")
    if len(segs) > 4:
        return False
    for s in segs:
        if not s or s in (".", "..") or s.strip() != s or s.endswith("."):
            return False
    return os.path.splitext(path)[1].lower() in ALLOWED_EXT


def public_der(openssl, key):
    return run([openssl, "pkey", "-in", key, "-pubout", "-outform", "DER"])


def sign_bytes(openssl, key, data, tmp):
    src = os.path.join(tmp, "data.bin")
    out = os.path.join(tmp, "sig.der")
    with open(src, "wb") as f:
        f.write(data)
    run([openssl, "dgst", "-sha256", "-sign", key, "-out", out, src])
    with open(out, "rb") as f:
        sig = f.read()
    # Самопроверка открытой частью того же ключа.
    pub = os.path.join(tmp, "pub.pem")
    with open(pub, "wb") as f:
        f.write(run([openssl, "pkey", "-in", key, "-pubout"]))
    run([openssl, "dgst", "-sha256", "-verify", pub, "-signature", out, src])
    for n in (src, out, pub):
        os.remove(n)
    return base64.b64encode(sig).decode("ascii")


def stamp_catalog(cat, days):
    """2026-12-24 (аудит №8): номер seq растёт с каждой подписью, expires_at — срок; касса не примет каталог старше принятого или просроченный."""
    cat["seq"] = int(cat.get("seq") or 0) + 1
    cat["expires_at"] = (dt.datetime.now(dt.timezone.utc) + dt.timedelta(days=days)).strftime("%Y-%m-%dT%H:%M:%SZ")


def revoke_keys(a):
    """2026-12-24 (аудит №8): добавить в каталог подписанный список отзыва ключей. Подписывает --key; его key_id не может быть в списке,
    и все ключи сразу отозвать нельзя (касса такой список не примет). Прежде отозванные остаются в списке."""
    if not a.catalog or not os.path.isfile(a.catalog):
        fail("для --revoke нужен существующий --catalog")
    openssl = find_openssl()
    signer = "nurcrm-mod-" + hashlib.sha256(public_der(openssl, a.key)).hexdigest()[:16]
    ids = [x.strip() for x in a.revoke.split(",") if x.strip()]
    if signer in ids:
        fail("ключ не может отозвать сам себя — подпишите другим ключом")
    with open(a.catalog, encoding="utf-8") as f:
        cat = json.load(f)
    prev = {}
    if isinstance(cat.get("key_revocation"), dict):
        try:
            prev = json.loads(base64.b64decode(cat["key_revocation"]["payload"]).decode("utf-8"))
        except (ValueError, KeyError):
            prev = {}
    revoked = sorted(set(prev.get("revoked_key_ids", [])) | set(ids))
    if signer in revoked:
        fail("подписывающий ключ уже отозван")
    payload = json.dumps({"seq": int(prev.get("seq") or 0) + 1, "revoked_key_ids": revoked}, ensure_ascii=False).encode("utf-8")
    tmp = tempfile.mkdtemp(prefix="nurmod-")
    try:
        cat["key_revocation"] = {"payload": base64.b64encode(payload).decode("ascii"),
                                 "sig": sign_bytes(openssl, a.key, REVOCATION_DOMAIN + payload, tmp)}
        if a.sign_catalog:
            stamp_catalog(cat, a.catalog_days)
        cat_bytes = json.dumps(cat, ensure_ascii=False, indent=2).encode("utf-8")
        with open(a.catalog, "wb") as f:
            f.write(cat_bytes)
        if a.sign_catalog:
            with open(a.catalog + ".sig", "w", encoding="ascii") as f:
                f.write(sign_bytes(openssl, a.key, CATALOG_DOMAIN + cat_bytes, tmp))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    print(f"Отозваны: {', '.join(revoked)} (подписал {signer}). Каталог: {a.catalog}")


def main():
    ap = argparse.ArgumentParser(description="Упаковка и подпись пакета модуля Маркетплейса NurCRM")
    ap.add_argument("source", nargs="?", help="папка с файлами пакета (card.json, icon.svg, media/…) и, по желанию, module.json")
    ap.add_argument("--key", required=True, help="путь к ЗАКРЫТОМУ ключу ECDSA P-256 (PEM); не печатается и не копируется")
    ap.add_argument("--out", default=".", help="куда положить zip и запись каталога")
    ap.add_argument("--module")
    ap.add_argument("--package-id")
    ap.add_argument("--version")
    ap.add_argument("--kind")
    ap.add_argument("--engine-level", type=int)
    ap.add_argument("--min-app")
    ap.add_argument("--max-app")
    ap.add_argument("--platforms", help="через запятую: win,linux,android")
    ap.add_argument("--paid", choices=["yes", "no"], help="платный модуль (пакет только при включённом модуле)")
    ap.add_argument("--url", help="адрес пакета для каталога (по умолчанию — адрес на сервере NurCRM)")
    ap.add_argument("--catalog", help="добавить/заменить запись в этом modules-catalog.json")
    ap.add_argument("--sign-catalog", action="store_true", help="подписать каталог целиком (<каталог>.sig) — для запасного каталога на GitHub")
    ap.add_argument("--catalog-days", type=int, default=CATALOG_DAYS, help="срок запасного каталога в днях (expires_at), по умолчанию 30")
    # 2026-12-24 (аудит №8, п. 4): отзыв утёкшего ключа без выпуска кассы — список отзыва в каталоге, подписанный ДРУГИМ ключом (--key — не отзываемый)
    ap.add_argument("--revoke", help="key_id через запятую: отозвать (нужен --catalog; пакет не собирается)")
    a = ap.parse_args()

    if not os.path.isfile(a.key):
        fail("нет файла ключа (путь --key)")
    if a.revoke:
        revoke_keys(a)
        return
    if not a.source:
        fail("нет папки источника")
    src = os.path.abspath(a.source)
    if not os.path.isdir(src):
        fail("нет папки источника")

    meta = {}
    meta_path = os.path.join(src, "module.json")
    if os.path.isfile(meta_path):
        with open(meta_path, encoding="utf-8") as f:
            meta = json.load(f)
    card = {}
    card_path = os.path.join(src, "card.json")
    if os.path.isfile(card_path):
        with open(card_path, encoding="utf-8") as f:
            card = json.load(f)

    def pick(name, cli):
        return cli if cli is not None else meta.get(name)

    module = pick("module", a.module) or card.get("module")
    if not module or not re.fullmatch(r"[a-z0-9_]{2,64}", module):
        fail("нет или неверный код модуля (module)")
    package_id = pick("package_id", a.package_id) or (module + ".content")
    if not re.fullmatch(r"[a-z0-9_]{2,64}(\.[a-z0-9_]{1,32})?", package_id) or not (package_id == module or package_id.startswith(module + ".")):
        fail("неверный package_id (должен начинаться с кода модуля)")
    version = pick("version", a.version)
    if not ver_ok(version):
        fail("нет или неверная версия пакета (a.b.c)")
    kind = (pick("kind", a.kind) or "content").lower()
    if kind not in DATA_KINDS:
        fail(f"kind «{kind}» не поддерживается (только данные: {', '.join(sorted(DATA_KINDS))})")
    engine = pick("engine_level", a.engine_level)
    if not isinstance(engine, int) or engine < 1:
        fail("нет engine_level (целое ≥ 1)")
    min_app = pick("min_app_version", a.min_app)
    if not ver_ok(min_app):
        fail("нет min_app_version (a.b.c)")
    max_app = pick("max_app_version", a.max_app)
    if max_app is not None and not ver_ok(max_app):
        fail("неверный max_app_version")
    platforms = a.platforms.split(",") if a.platforms else meta.get("platforms", ["win", "linux", "android"])
    platforms = [p.strip().lower() for p in platforms if p.strip()]
    if not platforms or any(p not in ("win", "linux", "android") for p in platforms):
        fail("platforms: win, linux, android")
    paid = (a.paid == "yes") if a.paid else bool(meta.get("paid", True))
    title = meta.get("title") or card.get("title")
    description = meta.get("description") or card.get("description")
    if not text5_ok(title):
        fail("нет названия на 5 языках (title: ru, ky, en, tr, uz)")
    if not text5_ok(description):
        fail("нет описания «что делает» на 5 языках (description: ru, ky, en, tr, uz)")
    icon = meta.get("icon") or card.get("icon") or "icon.svg"
    if not os.path.isfile(os.path.join(src, icon)) or os.path.splitext(icon)[1].lower() not in (".svg", ".png"):
        fail("нет значка (icon.svg или icon.png) — без значка пакет не принимается (правило 22.11)")

    # Файлы: всё из папки, кроме module.json (мета) и служебных имён.
    files = []
    for root, _dirs, names in os.walk(src):
        for n in sorted(names):
            full = os.path.join(root, n)
            rel = os.path.relpath(full, src).replace(os.sep, "/")
            if rel in ("module.json",):
                continue
            if rel in ("manifest.json", "manifest.sig"):
                fail(f"в источнике не должно быть {rel}")
            if not safe_rel(rel):
                fail(f"недопустимое имя или расширение файла: {rel}")
            size = os.path.getsize(full)
            if size > MAX_FILE:
                fail(f"файл больше 32 МБ: {rel}")
            with open(full, "rb") as f:
                sha = hashlib.sha256(f.read()).hexdigest()
            files.append({"path": rel, "size": size, "sha256": sha})
    files.sort(key=lambda x: x["path"])
    if len(files) > MAX_FILES:
        fail("слишком много файлов")
    if sum(f["size"] for f in files) > MAX_UNPACKED:
        fail("распакованный размер больше 64 МБ")
    if icon not in [f["path"] for f in files]:
        fail("значок не попал в список файлов")
    if "card.json" in [f["path"] for f in files] and card.get("module") not in (None, module):
        fail("card.json от другого модуля")

    openssl = find_openssl()
    spki = public_der(openssl, a.key)
    key_id = "nurcrm-mod-" + hashlib.sha256(spki).hexdigest()[:16]
    now = dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    manifest = {
        "schema_version": 1,
        "module": module,
        "package_id": package_id,
        "version": version,
        "kind": kind,
        "engine_level": engine,
        "platforms": platforms,
        "min_app_version": min_app,
        "max_app_version": max_app,
        "icon": icon,
        "title": {l: title[l] for l in LANGS},
        "description": {l: description[l] for l in LANGS},
        "key_id": key_id,
        "signature_alg": SIG_ALG,
        "created_at": now,
        "files": files,
    }
    manifest_bytes = json.dumps(manifest, ensure_ascii=False, indent=2).encode("utf-8")

    tmp = tempfile.mkdtemp(prefix="nurmod-")
    try:
        manifest_sig = sign_bytes(openssl, a.key, MANIFEST_DOMAIN + manifest_bytes, tmp)
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            def add(name, data):
                zi = zipfile.ZipInfo(name, FIXED_TIME)
                zi.compress_type = zipfile.ZIP_DEFLATED
                zi.external_attr = 0o644 << 16
                z.writestr(zi, data)
            add("manifest.json", manifest_bytes)
            add("manifest.sig", manifest_sig.encode("ascii"))
            for f in files:
                with open(os.path.join(src, f["path"].replace("/", os.sep)), "rb") as fh:
                    add(f["path"], fh.read())
        zip_bytes = buf.getvalue()
        if len(zip_bytes) > MAX_ZIP:
            fail(f"пакет больше 20 МБ ({len(zip_bytes)} байт)")
        os.makedirs(a.out, exist_ok=True)
        zip_name = f"{package_id}-{version}.zip"
        zip_path = os.path.join(a.out, zip_name)
        with open(zip_path, "wb") as f:
            f.write(zip_bytes)
        zip_sha = hashlib.sha256(zip_bytes).hexdigest()

        entry = {
            "module": module,
            "package_id": package_id,
            "version": version,
            "kind": kind,
            "engine_level": engine,
            "platforms": platforms,
            "min_app_version": min_app,
            "max_app_version": max_app,
            "size": len(zip_bytes),
            "sha256": zip_sha,
            "key_id": key_id,
            "signature_alg": SIG_ALG,
            "url": a.url or DEFAULT_URL.format(package_id=package_id, version=version),
            "paid": paid,
            "entitled": None,
            "revoked": False,
            "rollback": False,
            "published_at": now,
        }
        entry_path = os.path.join(a.out, f"{package_id}-{version}.catalog-entry.json")
        with open(entry_path, "w", encoding="utf-8") as f:
            json.dump(entry, f, ensure_ascii=False, indent=2)

        if a.catalog:
            cat = {"schema_version": 1, "packages": []}
            if os.path.isfile(a.catalog):
                with open(a.catalog, encoding="utf-8") as f:
                    cat = json.load(f)
            pk = [p for p in cat.get("packages", []) if not (p.get("package_id") == package_id and p.get("version") == version)]
            pk.append(entry)
            pk.sort(key=lambda p: (p.get("package_id", ""), [int(x) for x in p.get("version", "0.0.0").split(".")]))
            cat["schema_version"] = 1
            cat["generated_at"] = now
            cat["packages"] = pk
            if a.sign_catalog:
                stamp_catalog(cat, a.catalog_days)
            cat_bytes = json.dumps(cat, ensure_ascii=False, indent=2).encode("utf-8")
            with open(a.catalog, "wb") as f:
                f.write(cat_bytes)
            if a.sign_catalog:
                with open(a.catalog + ".sig", "w", encoding="ascii") as f:
                    f.write(sign_bytes(openssl, a.key, CATALOG_DOMAIN + cat_bytes, tmp))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print(f"Пакет: {zip_path}")
    print(f"  модуль {module}, пакет {package_id} {version}, kind {kind}, файлов {len(files)}, {len(zip_bytes)} байт")
    print(f"  sha256 {zip_sha}")
    print(f"  key_id {key_id}")
    print(f"Запись каталога: {entry_path}")
    if a.catalog:
        print(f"Каталог: {a.catalog}" + (" (+ .sig)" if a.sign_catalog else ""))


if __name__ == "__main__":
    main()
