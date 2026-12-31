#!/bin/sh
set -eu

usage() {
    echo "Usage: sh builder.sh [--mode 1|2|3] [--skip-tests]"
}

skip_tests=false
mode=
os_name=$(uname -s)
while [ "$#" -gt 0 ]; do
    case "$1" in
        --skip-tests) skip_tests=true ;;
        --mode)
            [ "$#" -ge 2 ] || { echo "--mode needs 1, 2, or 3." >&2; exit 2; }
            mode=$2
            shift
            ;;
        --help|-h) usage; exit 0 ;;
        *) echo "Unknown option: $1" >&2; usage >&2; exit 2 ;;
    esac
    shift
done

if [ -z "$mode" ]; then
    echo
    echo "Telegram Instant Archive - $os_name build"
    echo "  1. System install (current user)"
    echo "  2. Portable single-file app"
    echo "  3. Binaries and executable folder"
    printf "Choose 1, 2, or 3: "
    read -r mode
fi

case "$mode" in
    1|2|3) ;;
    *) echo "Choose 1, 2, or 3." >&2; exit 2 ;;
esac

script_dir=$(CDPATH= cd "$(dirname "$0")" && pwd)
project="$script_dir/src/TelegramInstantArchive/TelegramInstantArchive.csproj"
tests="$script_dir/tests/TelegramInstantArchive.Tests/TelegramInstantArchive.Tests.csproj"

if ! command -v dotnet >/dev/null 2>&1; then
    echo ".NET 8 SDK is required. Install it from https://dotnet.microsoft.com/download/dotnet/8.0" >&2
    exit 1
fi

machine=$(uname -m)
case "$os_name" in
    Linux)
        framework=net8.0
        case "$machine" in
            x86_64|amd64) runtime_identifier=linux-x64 ;;
            aarch64|arm64) runtime_identifier=linux-arm64 ;;
            *) echo "Unsupported Linux architecture: $machine" >&2; exit 1 ;;
        esac
        ;;
    Darwin)
        framework=net8.0
        case "$machine" in
            arm64|aarch64) runtime_identifier=osx-arm64 ;;
            x86_64|amd64) runtime_identifier=osx-x64 ;;
            *) echo "Unsupported macOS architecture: $machine" >&2; exit 1 ;;
        esac
        ;;
    *)
        echo "builder.sh supports Linux and macOS. Run builder.ps1 on Windows." >&2
        exit 1
        ;;
esac

stamp=$(date +%Y%m%d-%H%M%S)-$$
output="$script_dir/publish/local/$runtime_identifier/$stamp"
single_file=false
if [ "$mode" = "2" ]; then
    single_file=true
fi

if [ "$skip_tests" = false ]; then
    echo "Running tests..."
    dotnet test "$tests" --configuration Release
fi

echo "Publishing self-contained $runtime_identifier application..."
dotnet publish "$project" \
    --framework "$framework" \
    --configuration Release \
    --runtime "$runtime_identifier" \
    --self-contained true \
    "-p:PublishSingleFile=$single_file" \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:DebugSymbols=false \
    -p:DebugType=None \
    --output "$output"

if [ "$mode" = "1" ]; then
    if [ "$os_name" = "Darwin" ]; then
        bundle="$HOME/Applications/Telegram Instant Archive.app"
        install_directory="$bundle/Contents/MacOS"
        mkdir -p "$install_directory"
        cp -R "$output"/. "$install_directory"/
        cat > "$bundle/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Telegram Instant Archive</string>
  <key>CFBundleDisplayName</key><string>Telegram Instant Archive</string>
  <key>CFBundleIdentifier</key><string>org.telegraminstantarchive.desktop</string>
  <key>CFBundleExecutable</key><string>TelegramInstantArchive</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>1</string>
</dict>
</plist>
PLIST
        echo
        echo "Installed for the current macOS user:"
        echo "  $bundle"
    else
        install_directory="$HOME/.local/opt/TelegramInstantArchive"
        mkdir -p "$install_directory"
        cp -R "$output"/. "$install_directory"/
        applications_directory="$HOME/.local/share/applications"
        mkdir -p "$applications_directory"
        printf '[Desktop Entry]\nType=Application\nName=Telegram Instant Archive\nExec="%s/TelegramInstantArchive"\nTerminal=false\nCategories=Utility;\n' \
            "$install_directory" > "$applications_directory/telegram-instant-archive.desktop"
        chmod +x "$install_directory/TelegramInstantArchive"
        echo
        echo "Installed for the current Linux user:"
        echo "  $install_directory/TelegramInstantArchive"
        echo "  Desktop entry: $applications_directory/telegram-instant-archive.desktop"
    fi
    exit 0
fi

echo
if [ "$mode" = "2" ]; then
    echo "Portable build complete:"
    echo "  $output/TelegramInstantArchive"
else
    echo "Binaries-and-executable build complete:"
    echo "  $output/TelegramInstantArchive and bundled dependencies"
fi
