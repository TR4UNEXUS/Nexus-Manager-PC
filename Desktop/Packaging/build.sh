#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
rid="$1"
destination="$2"
mkdir -p "$destination"
destination=$(cd "$destination" && pwd)
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
version=$(dotnet msbuild Desktop/Desktop.csproj -getProperty:Version)
case "$rid" in
  osx-x64|osx-arm64)
    root="$stage/root/Applications/Nexus Manager.app/Contents"
    payload="$root/Resources/runtime"; mkdir -p "$payload" "$root/Frameworks" "$root/MacOS";
    cc -O2 Desktop/Packaging/mac-launcher.c -o "$root/MacOS/NexusManager";;
  linux-x64|linux-arm64)
    root="$stage/root"
    payload="$root/opt/nexus-manager"; mkdir -p "$payload";;
  *) echo "Unsupported target: $rid" >&2; exit 1;;
esac
publish() {
  dotnet publish "$1" -c Release -r "$rid" --self-contained true -o "$2" -p:DebugType=None -p:DebugSymbols=false -p:PublishSingleFile=false
}
publish Desktop/Desktop.csproj "$payload"
publish CompressionHost/CompressionHost.csproj "$payload/Compression"
publish UnixDisk/UnixDisk.csproj "$payload/Disk"
install -m 644 CompressionHost/upstream/LICENSE "$payload/Compression/LICENSE"
install -m 644 Windows/Packaging/notices/{TitleDB-LICENSE.txt,ZstdSharp-LICENSE.txt,DOTNET10-LICENSE.txt,DOTNET10-NOTICES.txt,Nexus-HATS-Desktop-LICENSE.txt} "$payload/"
cc -O2 Desktop/Packaging/mtp.c -o "$payload/nexus-mtp" $(pkg-config --cflags --libs libmtp)
if [[ "$rid" == linux-* ]]; then
  arch=amd64; [[ "$rid" == linux-arm64 ]] && arch=arm64
  install -d "$root/DEBIAN" "$root/usr/share/applications" "$root/usr/share/pixmaps" "$root/usr/bin"
  ln -s /opt/nexus-manager/NexusManager "$root/usr/bin/nexus-manager"
  install -m644 Desktop/Assets/nexus.png "$root/usr/share/pixmaps/nexus-manager.png"
  cat > "$root/usr/share/applications/nexus-manager.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=Nexus Manager
Comment=Manage your Switch and USB game library
Exec=/opt/nexus-manager/NexusManager
Icon=nexus-manager
Categories=Utility;Game;
Terminal=false
EOF
  cat > "$root/DEBIAN/control" <<EOF
Package: nexus-manager
Version: $version
Architecture: $arch
Maintainer: TR4UNEXUS <noreply@users.noreply.github.com>
Depends: libc6, libfontconfig1, libx11-6, libxext6, libxrandr2, libice6, libsm6, libxi6, libxcursor1, libgl1, libmtp9 | libmtp9t64, libicu74 | libicu76 | libicu72 | libicu78, libssl3 | libssl3t64, usbutils, util-linux, parted, dosfstools, pkexec, udev, libsecret-tools
Description: Nexus Manager for Switch USB libraries and transfers
EOF
  dpkg-deb --root-owner-group -Zxz -z3 --build "$root" "$destination/Nexus-Manager-linux-$arch.deb"
else
  arch=Intel; [[ "$rid" == osx-arm64 ]] && arch=Apple-Silicon
  dylibbundler -od -b -x "$payload/nexus-mtp" -d "$root/Frameworks/" -p '@executable_path/../../Frameworks/'
  mkdir -p "$root/Resources/licenses"
  for dependency in libmtp libusb libusb-compat jpeg-turbo libgcrypt libgpg-error gettext libiconv; do
    cellar="$(brew --prefix "$dependency" 2>/dev/null || true)"
    if [[ -d "$cellar" ]]; then
      find -L "$cellar" -maxdepth 2 -type f \( -name 'COPYING*' -o -name 'LICENSE*' \) -print | while IFS= read -r license; do
        cp "$license" "$root/Resources/licenses/$dependency-$(basename "$license")"
      done
    fi
  done
  for size in 16 32 128 256 512; do
    mkdir -p "$stage/Nexus.iconset"
    sips -s format png -z "$size" "$size" Desktop/Assets/nexus.png --out "$stage/Nexus.iconset/icon_${size}x${size}.png" >/dev/null
    sips -s format png -z "$((size*2))" "$((size*2))" Desktop/Assets/nexus.png --out "$stage/Nexus.iconset/icon_${size}x${size}@2x.png" >/dev/null
  done
  iconutil -c icns "$stage/Nexus.iconset" -o "$root/Resources/Nexus.icns"
  cat > "$root/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>io.github.tr4unexus.nexusmanager</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleExecutable</key><string>NexusManager</string>
<key>CFBundleName</key><string>Nexus Manager</string>
<key>CFBundleIconFile</key><string>Nexus.icns</string>
<key>CFBundleShortVersionString</key><string>$version</string><key>CFBundleVersion</key><string>$version</string>
<key>LSMinimumSystemVersion</key><string>14.0</string>
<key>NSHighResolutionCapable</key><true/>
<key>NSLocalNetworkUsageDescription</key><string>Find and connect to your paired Nintendo Switch.</string>
<key>NSRemovableVolumesUsageDescription</key><string>Manage the games and HATS files on your selected USB drive or SD card.</string>
</dict></plist>
EOF
  while IFS= read -r -d '' file; do
    if /usr/bin/file -b "$file" | grep -q 'Mach-O'; then
      # The SDK can ship an already signed garbage collector. Keep its valid signature.
      if [[ "${file##*/}" == libclrgc.dylib ]] && codesign --verify --strict "$file" 2>/dev/null; then
        continue
      fi
      codesign --force --sign - "$file"
    fi
  done < <(find "$root/Frameworks" "$payload" -type f \( -perm -111 -o -name '*.dylib' \) -print0)
  codesign --force --sign - "$stage/root/Applications/Nexus Manager.app"
  codesign --verify --strict "$stage/root/Applications/Nexus Manager.app"
  pkgbuild --root "$stage/root" --identifier io.github.tr4unexus.nexusmanager.pkg --version "$version" --install-location / "$destination/Nexus-Manager-macOS-$arch.pkg"
fi

