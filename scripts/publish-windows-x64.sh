#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
FRONTEND_DIR="$ROOT_DIR/frontend"
DESKTOP_PROJECT="$ROOT_DIR/desktop/src/Pulvez.Desktop/Pulvez.Desktop.csproj"
API_PROJECT="$ROOT_DIR/backend/src/Pulvez.Api/Pulvez.Api.csproj"
EXIFTOOL_VERSION="13.71"
EXIFTOOL_SHA256="5f3fbd6803f8e5850aa7c998e3d482b7c3cd6bd2729d642cfa3d7fd85953bd09"
SKIASHARP_VERSION="3.119.1"

NODE_BIN="$(command -v node || true)"
if [[ -z "$NODE_BIN" ]] || [[ "$("$NODE_BIN" -p 'Number(process.versions.node.split(".")[0])')" -lt 22 ]]; then
  NODE_BIN=""
  for candidate in "$HOME"/.nvm/versions/node/v*/bin/node; do
    if [[ -x "$candidate" ]] && [[ "$("$candidate" -p 'Number(process.versions.node.split(".")[0])')" -ge 22 ]]; then
      NODE_BIN="$candidate"
    fi
  done
fi

if [[ -z "$NODE_BIN" ]]; then
  printf 'Node.js 22 ou superior não foi encontrado. Instale-o ou ative-o no WSL.\n' >&2
  exit 1
fi

export PATH="$(dirname "$NODE_BIN"):$PATH"
if ! command -v npm >/dev/null 2>&1; then
  printf 'npm não foi encontrado junto ao Node.js selecionado.\n' >&2
  exit 1
fi

if ! command -v dotnet >/dev/null 2>&1; then
  printf 'O SDK .NET 10 não foi encontrado no WSL.\n' >&2
  exit 1
fi

NUGET_PACKAGES_DIR="${NUGET_PACKAGES:-$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //')}"

for required_tool in curl unzip sha256sum; do
  if ! command -v "$required_tool" >/dev/null 2>&1; then
    printf 'A ferramenta %s é necessária para empacotar o ExifTool.\n' "$required_tool" >&2
    exit 1
  fi
done

PUBLISH_DIR="$ROOT_DIR/artifacts/windows-x64-$(date -u +%Y%m%d-%H%M%S)"
if [[ -e "$PUBLISH_DIR" ]]; then
  printf 'O diretório de saída já existe; não será sobrescrito: %s\n' "$PUBLISH_DIR" >&2
  exit 1
fi

printf 'Compilando frontend com Node.js %s...\n' "$("$NODE_BIN" --version)"
npm --prefix "$FRONTEND_DIR" ci
npm --prefix "$FRONTEND_DIR" run build

if [[ ! -s "$ROOT_DIR/backend/src/Pulvez.Api/wwwroot/index.html" ]]; then
  printf 'O build do frontend não gerou backend/src/Pulvez.Api/wwwroot/index.html.\n' >&2
  exit 1
fi

mkdir -p "$PUBLISH_DIR/backend"

printf 'Publicando backend self-contained para win-x64...\n'
dotnet publish "$API_PROJECT" \
  --configuration Release \
  --runtime win-x64 \
  --self-contained true \
  --output "$PUBLISH_DIR/backend" \
  -p:UseAppHost=true \
  -p:PublishSingleFile=false

SKIASHARP_LICENSE="$NUGET_PACKAGES_DIR/skiasharp/$SKIASHARP_VERSION/LICENSE.txt"
SKIASHARP_NATIVE_PACKAGE="$NUGET_PACKAGES_DIR/skiasharp.nativeassets.win32/$SKIASHARP_VERSION"
if [[ ! -s "$PUBLISH_DIR/backend/libSkiaSharp.dll" ]]; then
  printf 'A biblioteca nativa libSkiaSharp.dll não foi incluída no backend Windows x64.\n' >&2
  exit 1
fi
if [[ ! -s "$SKIASHARP_LICENSE" ]] ||
   [[ ! -s "$SKIASHARP_NATIVE_PACKAGE/LICENSE.txt" ]] ||
   [[ ! -s "$SKIASHARP_NATIVE_PACKAGE/THIRD-PARTY-NOTICES.txt" ]]; then
  printf 'Os avisos/licenças do SkiaSharp não foram encontrados no cache NuGet.\n' >&2
  exit 1
fi
cp "$SKIASHARP_LICENSE" "$PUBLISH_DIR/backend/SkiaSharp-LICENSE.txt"
cp "$SKIASHARP_NATIVE_PACKAGE/LICENSE.txt" \
  "$PUBLISH_DIR/backend/SkiaSharp-NativeAssets-Win32-LICENSE.txt"
cp "$SKIASHARP_NATIVE_PACKAGE/THIRD-PARTY-NOTICES.txt" \
  "$PUBLISH_DIR/backend/SkiaSharp-NativeAssets-Win32-THIRD-PARTY-NOTICES.txt"

EXIFTOOL_ARCHIVE="$PUBLISH_DIR/exiftool-${EXIFTOOL_VERSION}_64.zip"
EXIFTOOL_STAGE="$PUBLISH_DIR/.exiftool-stage"
EXIFTOOL_SOURCE="$EXIFTOOL_STAGE/exiftool-${EXIFTOOL_VERSION}_64"
EXIFTOOL_URL="https://sourceforge.net/projects/exiftool/files/exiftool-${EXIFTOOL_VERSION}_64.zip/download"

printf 'Baixando ExifTool oficial para Windows x64 (versão %s)...\n' "$EXIFTOOL_VERSION"
curl --fail --location --retry 3 --silent --show-error \
  --output "$EXIFTOOL_ARCHIVE" \
  "$EXIFTOOL_URL"
if ! printf '%s  %s\n' "$EXIFTOOL_SHA256" "$EXIFTOOL_ARCHIVE" |
  sha256sum --check --status; then
  printf 'O SHA-256 do pacote oficial do ExifTool não corresponde ao esperado.\n' >&2
  exit 1
fi

mkdir -p "$EXIFTOOL_STAGE"
unzip -q "$EXIFTOOL_ARCHIVE" -d "$EXIFTOOL_STAGE"
if [[ ! -f "$EXIFTOOL_SOURCE/exiftool(-k).exe" ]] ||
   [[ ! -d "$EXIFTOOL_SOURCE/exiftool_files" ]] ||
   [[ ! -s "$EXIFTOOL_SOURCE/exiftool_files/LICENSE" ]] ||
   [[ ! -s "$EXIFTOOL_SOURCE/exiftool_files/Licenses_Strawberry_Perl.zip" ]]; then
  printf 'O arquivo oficial do ExifTool está incompleto ou em formato inesperado.\n' >&2
  exit 1
fi

cp "$EXIFTOOL_SOURCE/exiftool(-k).exe" "$PUBLISH_DIR/backend/exiftool.exe"
cp -a "$EXIFTOOL_SOURCE/exiftool_files" "$PUBLISH_DIR/backend/exiftool_files"
cp "$ROOT_DIR/THIRD-PARTY-NOTICES.txt" "$PUBLISH_DIR/backend/"
chmod -R u+w "$EXIFTOOL_STAGE"
rm -r "$EXIFTOOL_STAGE"
rm -f "$EXIFTOOL_ARCHIVE"

printf 'Publicando desktop self-contained para win-x64...\n'
dotnet publish "$DESKTOP_PROJECT" \
  --configuration Release \
  --runtime win-x64 \
  --self-contained true \
  --output "$PUBLISH_DIR" \
  -p:UseAppHost=true \
  -p:PublishSingleFile=false

if [[ ! -f "$PUBLISH_DIR/Pulvez.Desktop.exe" ]]; then
  printf 'O executável Pulvez.Desktop.exe não foi encontrado na publicação.\n' >&2
  exit 1
fi

if [[ ! -f "$PUBLISH_DIR/backend/Pulvez.Api.exe" ]]; then
  printf 'O executável backend/Pulvez.Api.exe não foi encontrado na publicação.\n' >&2
  exit 1
fi

if [[ ! -s "$PUBLISH_DIR/backend/wwwroot/index.html" ]]; then
  printf 'Os arquivos do frontend não foram incluídos em backend/wwwroot.\n' >&2
  exit 1
fi

if [[ ! -s "$PUBLISH_DIR/backend/exiftool.exe" ]] ||
   [[ ! -s "$PUBLISH_DIR/backend/exiftool_files/exiftool.pl" ]] ||
   [[ ! -s "$PUBLISH_DIR/backend/exiftool_files/LICENSE" ]] ||
   [[ ! -s "$PUBLISH_DIR/backend/THIRD-PARTY-NOTICES.txt" ]]; then
  printf 'O ExifTool ou seus avisos/licenças não foram incluídos na publicação.\n' >&2
  exit 1
fi

if [[ ! -s "$PUBLISH_DIR/backend/libSkiaSharp.dll" ]] ||
   [[ ! -s "$PUBLISH_DIR/backend/SkiaSharp-LICENSE.txt" ]] ||
   [[ ! -s "$PUBLISH_DIR/backend/SkiaSharp-NativeAssets-Win32-LICENSE.txt" ]] ||
   [[ ! -s "$PUBLISH_DIR/backend/SkiaSharp-NativeAssets-Win32-THIRD-PARTY-NOTICES.txt" ]]; then
  printf 'O runtime nativo ou os avisos/licenças do SkiaSharp não foram incluídos na publicação.\n' >&2
  exit 1
fi

if ! find "$PUBLISH_DIR" -type f -path '*/runtimes/win-x64/native/WebView2Loader.dll' -print -quit | grep -q .; then
  printf 'O WebView2Loader.dll x64 não foi incluído na publicação do desktop.\n' >&2
  exit 1
fi

if find "$PUBLISH_DIR" -type f \( -name 'agrovision.db*' -o -name 'appsettings.Local.json' \) -print -quit | grep -q .; then
  printf 'A publicação contém banco local ou configuração privada; saída rejeitada.\n' >&2
  exit 1
fi

printf '\nPublicação pronta em:\n%s\n' "$PUBLISH_DIR"
printf 'Copie a pasta inteira para um diretório gravável no Windows e execute Pulvez.Desktop.exe.\n'
