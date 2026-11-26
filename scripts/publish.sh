#!/usr/bin/env bash
# Uygulamayı paketler (ALT-11): .NET kurulu olmayan bir bilgisayarda da çalışan (self-contained) çıktı üretir.
#
# Kullanım (repo kökünden):
#   ./scripts/publish.sh                    # varsayılan: osx-arm64 ve win-x64
#   ./scripts/publish.sh osx-arm64          # yalnızca Apple Silicon Mac
#   VERSION=1.0.0 ./scripts/publish.sh win-x64 osx-x64
#
# Çıktılar artifacts/ altına yazılır (git'e girmez):
#   artifacts/BorsaTahmin-osx-arm64.app  ve  .zip
#   artifacts/BorsaTahmin-win-x64.zip
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PROJECT="$ROOT/src/BorsaTahmin.App/BorsaTahmin.App.csproj"
OUT="$ROOT/artifacts"
VERSION="${VERSION:-0.1.0}"

if [ "$#" -eq 0 ]; then
  set -- osx-arm64 win-x64
fi

mkdir -p "$OUT"

for RID in "$@"; do
  echo "==> $RID ($VERSION)"
  PUBLISH_DIR="$OUT/publish/$RID"
  rm -rf "$PUBLISH_DIR"
  dotnet publish "$PROJECT" -c Release -r "$RID" --self-contained true -p:Version="$VERSION" -o "$PUBLISH_DIR"

  case "$RID" in
    osx-*)
      # macOS: çıktıyı .app paketine koy (Finder'dan çift tıklanabilsin).
      APP="$OUT/BorsaTahmin-$RID.app"
      rm -rf "$APP"
      mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
      cp -R "$PUBLISH_DIR/." "$APP/Contents/MacOS/"
      sed "s/__VERSION__/$VERSION/g" "$ROOT/scripts/macos/Info.plist" > "$APP/Contents/Info.plist"

      # Apple Silicon imzasız uygulamayı çalıştırmaz; yerel (ad-hoc) imza yeterli.
      # Başka bilgisayarlarda Gatekeeper uyarısı çıkar: sağ tık → Aç. (Uyarısız dağıtım Apple Developer imzası ister.)
      if command -v codesign >/dev/null 2>&1; then
        codesign --force --deep --sign - "$APP"
      fi

      rm -f "$OUT/BorsaTahmin-$RID.zip"
      if command -v ditto >/dev/null 2>&1; then
        (cd "$OUT" && ditto -c -k --keepParent "BorsaTahmin-$RID.app" "BorsaTahmin-$RID.zip")
      else
        (cd "$OUT" && zip -qry "BorsaTahmin-$RID.zip" "BorsaTahmin-$RID.app")
      fi
      ;;
    *)
      rm -f "$OUT/BorsaTahmin-$RID.zip"
      (cd "$PUBLISH_DIR" && zip -qr "$OUT/BorsaTahmin-$RID.zip" .)
      ;;
  esac
done

echo "Paketler hazır: $OUT"
