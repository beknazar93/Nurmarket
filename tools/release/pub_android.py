# -*- coding: utf-8 -*-
# 2026-12-12 (аудит 12.12, п. 9): выпуск Android с APK по архитектурам. Касса 1.18.6 и старше берёт ПЕРВЫЙ .apk выпуска,
# поэтому универсальный APK обязан загружаться первым — скрипт проверяет это сам, а не по тексту в AI_HANDOFF.md.
# Запуск из корня репозитория:
#   python tools/release/pub_android.py 1.18.7 C:\путь\к\apk [--stable]
# Без --stable — тестовый выпуск (prerelease). Токен — через gh_release (token.txt в корне), не печатается.
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import gh_release as g  # noqa: E402

REPO = "beknazar93/Nurmarket-Android"
ABIS = ["", "-arm64-v8a", "-armeabi-v7a"]  # порядок загрузки: универсальный первым


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    if len(args) != 2:
        raise SystemExit("использование: pub_android.py ВЕРСИЯ ПАПКА_APK [--stable]")
    ver, apk_dir = args
    stable = "--stable" in sys.argv
    files = [f"nurmarket-kassa-android-{ver}{abi}.apk" for abi in ABIS]
    for n in files:
        p = os.path.join(apk_dir, n)
        if not os.path.isfile(p):
            raise SystemExit("нет файла: " + p)
    # Универсальный должен быть самым большим (в нём все архитектуры) — защита от перепутанных файлов.
    sizes = [os.path.getsize(os.path.join(apk_dir, n)) for n in files]
    if sizes[0] <= max(sizes[1:]):
        raise SystemExit("универсальный APK не больше архитектурных — похоже, файлы перепутаны")

    notes = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "NurMarketKassa.Avalonia",
                         "NurMarketKassa.Avalonia", f"release-notes-{ver}.md")
    g.REPO = REPO
    title = "NurCRM Kassa Android " + ver + ("" if stable else " (тестовая)")
    body = g.read_body(notes)
    body = "## NurCRM Kassa для Android " + ver + ("" if stable else " (тестовая)") + "\n" + body.split("\n", 1)[1]
    tag = "android-" + ver
    rel = g.find_release(tag)
    if rel is None:
        st, rel = g.api("POST", f"https://api.github.com/repos/{REPO}/releases", {
            "tag_name": tag, "target_commitish": "main", "name": title, "body": body, "draft": True, "prerelease": not stable})
        print("создан черновик:", st, flush=True)
        if st != 201:
            raise SystemExit(rel)
    for n in files:
        p = os.path.join(apk_dir, n)
        have = {a["name"]: a for a in g.release_assets(rel)}
        if n in have and have[n].get("state") == "uploaded" and have[n].get("size") == os.path.getsize(p):
            print("уже есть", n, flush=True)
        else:
            g.upload(rel, p)
    # Проверка порядка: первым .apk в выпуске должен быть универсальный.
    apks = [a["name"] for a in g.release_assets(rel) if a["name"].endswith(".apk")]
    if not apks or apks[0] != files[0]:
        raise SystemExit("первым в выпуске стоит не универсальный APK: " + ", ".join(apks) + " — не публикую")
    if rel.get("draft"):
        st, rel = g.api("PATCH", f"https://api.github.com/repos/{REPO}/releases/{rel['id']}",
                        {"draft": False, "prerelease": not stable, "body": body})
        print("опубликован:", st, flush=True)
    print("готово:", rel["html_url"], "prerelease =", rel["prerelease"], flush=True)


if __name__ == "__main__":
    main()
