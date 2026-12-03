#!/usr/bin/env bash
set -euo pipefail

# Собирает .deb пакет BookSpeaker (amd64) для Linux Mint 22.1 / Ubuntu 24.04 / Debian 12+.
# Использование: ./packaging/linux/build-deb.sh <publish_dir> <output_dir> [version]

PUBLISH_DIR="${1:?Укажите путь к опубликованным файлам linux-x64}"
OUTPUT_DIR="${2:?Укажите папку для готового .deb}"
VERSION="${3:-1.0.0}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_BOOKSPEAKER_DIR="$(cd "${SCRIPT_DIR}/../.." && pwd)"

PKG_NAME="bookspeaker"
ARCH="amd64"
STAGE_DIR="$(mktemp -d)"
trap 'rm -rf "${STAGE_DIR}"' EXIT

mkdir -p "${STAGE_DIR}/DEBIAN"
mkdir -p "${STAGE_DIR}/opt/bookspeaker"
mkdir -p "${STAGE_DIR}/usr/bin"
mkdir -p "${STAGE_DIR}/usr/share/applications"
mkdir -p "${STAGE_DIR}/usr/share/bookspeaker/samples"

# Копируем опубликованные файлы приложения (.NET 10 self-contained linux-x64 + нативные библиотеки Avalonia).
cp -a "${PUBLISH_DIR}/." "${STAGE_DIR}/opt/bookspeaker/"
chmod 0755 "${STAGE_DIR}/opt/bookspeaker/bookspeaker"

# Символическая ссылка в /usr/bin.
ln -s /opt/bookspeaker/bookspeaker "${STAGE_DIR}/usr/bin/bookspeaker"

# Ярлык для меню приложений Cinnamon / GNOME / KDE.
install -m 0644 "${SCRIPT_DIR}/bookspeaker.desktop" "${STAGE_DIR}/usr/share/applications/bookspeaker.desktop"

# Иконки разных размеров в hicolor theme.
for sz in 32 48 64 128 256; do
  mkdir -p "${STAGE_DIR}/usr/share/icons/hicolor/${sz}x${sz}/apps"
  install -m 0644 "${SCRIPT_DIR}/icons/bookspeaker-${sz}.png" \
    "${STAGE_DIR}/usr/share/icons/hicolor/${sz}x${sz}/apps/bookspeaker.png"
done

# Тестовые книги и документация.
cp -a "${REPO_BOOKSPEAKER_DIR}/samples/." "${STAGE_DIR}/usr/share/bookspeaker/samples/"
install -m 0644 "${REPO_BOOKSPEAKER_DIR}/README.md" "${STAGE_DIR}/usr/share/bookspeaker/README.md"

INSTALLED_SIZE="$(du -sk "${STAGE_DIR}/opt" "${STAGE_DIR}/usr" | awk '{s+=$1} END {print s}')"

cat > "${STAGE_DIR}/DEBIAN/control" <<EOF
Package: ${PKG_NAME}
Version: ${VERSION}
Section: utils
Priority: optional
Architecture: ${ARCH}
Installed-Size: ${INSTALLED_SIZE}
Maintainer: BookSpeaker Project <bookspeaker@local>
Depends: libc6, libstdc++6, libicu74 | libicu72 | libicu70 | libicu67, libfontconfig1, libx11-6, libice6, libsm6
Recommends: rhvoice, rhvoice-russian, espeak-ng, pulseaudio-utils | pipewire-pulse | alsa-utils
Description: BookSpeaker — локальная читалка книг с озвучиванием (FB2, FB2.ZIP, TXT)
 Нативное 64-разрядное приложение для чтения электронных книг (.fb2, .fb2.zip, .txt)
 с локальным офлайн-озвучиванием через RHVoice, Piper TTS и eSpeak NG.
 Поддерживает регулировку громкости в реальном времени, масштабирование шрифта
 Ctrl+колесо мыши, светлую и тёмную темы и сохранение позиции чтения.
EOF

cat > "${STAGE_DIR}/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
exit 0
EOF
chmod 0755 "${STAGE_DIR}/DEBIAN/postinst"

cat > "${STAGE_DIR}/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
exit 0
EOF
chmod 0755 "${STAGE_DIR}/DEBIAN/postrm"

mkdir -p "${OUTPUT_DIR}"
DEB_PATH="${OUTPUT_DIR}/${PKG_NAME}_${VERSION}_${ARCH}.deb"
dpkg-deb --build --root-owner-group "${STAGE_DIR}" "${DEB_PATH}"

echo "Собран пакет: ${DEB_PATH}"
dpkg-deb --info "${DEB_PATH}"
ls -lh "${DEB_PATH}"
