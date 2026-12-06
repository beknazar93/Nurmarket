#!/bin/sh
# 2026-10-29: ярлыки кассы и программы владельца в меню приложений Linux (без прав администратора).
# Запуск:  ./install-desktop.sh      Удаление ярлыков:  ./install-desktop.sh --remove
DIR="$(cd "$(dirname "$0")" && pwd)"
APPS="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
ICONS="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"
DATA="${XDG_DATA_HOME:-$HOME/.local/share}/NurMarketKassa"
if [ "$1" = "--remove" ]; then
  rm -f "$APPS/nurmarket-kassa.desktop" "$APPS/nurmarket-owner.desktop" "$ICONS/nurmarket-kassa.png" "$DATA/install-choice.pending" "$DATA/owner-shortcut.created" "$DATA/owner-shortcut.state"
  echo "Ярлыки удалены."
  exit 0
fi
# Права на запуск (при распаковке не из tar.gz они могли потеряться).
chmod +x "$DIR/NurMarketKassa.Avalonia" "$DIR/nurmarket-owner.sh" 2>/dev/null
mkdir -p "$APPS" "$ICONS"
cp "$DIR/nurmarket-kassa.png" "$ICONS/nurmarket-kassa.png"
# 2026-12-04: значок программы владельца. Первая установка (значков ещё нет) — касса решит после первого входа по тарифу.
# Значок владельца уже есть — обновляем; есть только значок кассы — программу владельца убрали, не возвращаем
# (вернуть: касса → Настройки → Обновления → «Программа владельца»).
OWNER=no
if [ -f "$APPS/nurmarket-owner.desktop" ]; then
  OWNER=yes
elif [ ! -f "$APPS/nurmarket-kassa.desktop" ] && [ ! -f "$DATA/owner-shortcut.created" ]; then
  mkdir -p "$DATA" && : > "$DATA/install-choice.pending"
fi
cat > "$APPS/nurmarket-kassa.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=NurCRM Kassa
Name[ru]=NurCRM Касса
Comment=Касса NurCRM (Нур СРМ)
Exec="$DIR/NurMarketKassa.Avalonia"
Path=$DIR
Icon=$ICONS/nurmarket-kassa.png
Terminal=false
Categories=Office;Finance;
StartupWMClass=NurMarketKassa.Avalonia
EOF
if [ "$OWNER" = yes ]; then
cat > "$APPS/nurmarket-owner.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=NurCRM Owner
Name[ru]=NurCRM Владелец
Comment=Программа владельца NurCRM
Exec="$DIR/NurMarketKassa.Avalonia" --owner
Path=$DIR
Icon=$ICONS/nurmarket-kassa.png
Terminal=false
Categories=Office;Finance;
StartupWMClass=NurMarketKassa.Avalonia
EOF
chmod +x "$APPS/nurmarket-owner.desktop"
fi
chmod +x "$APPS/nurmarket-kassa.desktop"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$APPS" 2>/dev/null
if [ "$OWNER" = yes ]; then
  echo "Готово: «NurCRM Касса» и «NurCRM Владелец» есть в меню приложений."
else
  echo "Готово: «NurCRM Касса» есть в меню приложений. Значок «NurCRM Владелец» касса добавит после входа, если он нужен на вашем тарифе."
fi
