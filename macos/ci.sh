#!/usr/bin/env bash
# This script is for an ephemeral GitHub-hosted Mac. Local builds use release.py.
set -euo pipefail
[[ $RUNNER_OS == macOS && $GITHUB_ACTIONS == true && $RUNNER_ENVIRONMENT == github-hosted ]]
umask 077
work=$(mktemp -d "$RUNNER_TEMP/halo-mac.XXXXXX")
keychain="$work/signing.keychain-db"
cleanup() {
    if [[ -f $keychain ]]; then security delete-keychain "$keychain"; fi
    rm -f -- "$work/app.p12" "$work/notary.p8"
}
trap cleanup EXIT

args=(--output "$RUNNER_TEMP/mac-release")
if [[ "$DISTRIBUTE" == true ]]; then
    : "${SIGN_IDENTITY:?Define MACOS_SIGN_IDENTITY in the macos-release environment}"
    : "${MAC_CERTIFICATE_P12_BASE64:?Missing the Developer ID Application certificate}"
    : "${MAC_CERTIFICATE_PASSWORD:?Missing the certificate password}"
    : "${MAC_NOTARY_KEY_BASE64:?Missing the App Store Connect key}"
    : "${MAC_NOTARY_KEY_ID:?Missing the App Store Connect key ID}"
    : "${MAC_NOTARY_ISSUER_ID:?Missing the App Store Connect issuer ID}"
    printf '%s' "$MAC_CERTIFICATE_P12_BASE64" | base64 -D > "$work/app.p12"
    printf '%s' "$MAC_NOTARY_KEY_BASE64" | base64 -D > "$work/notary.p8"
    unset MAC_CERTIFICATE_P12_BASE64 MAC_NOTARY_KEY_BASE64
    pass=$(openssl rand -hex 24)
    security create-keychain -p "$pass" "$keychain"
    security set-keychain-settings -lut 21600 "$keychain"
    security unlock-keychain -p "$pass" "$keychain"
    security import "$work/app.p12" -P "$MAC_CERTIFICATE_PASSWORD" -T /usr/bin/codesign -k "$keychain"
    unset MAC_CERTIFICATE_PASSWORD
    rm -f -- "$work/app.p12"
    security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$pass" "$keychain" >/dev/null
    unset pass
    security list-keychains -d user -s "$keychain" "$HOME/Library/Keychains/login.keychain-db"
    export MAC_NOTARY_KEY_FILE="$work/notary.p8"
    args+=(--notarize)
fi

umask 022
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_PROCESSOR_COUNT=1
dotnet build Tests/HaloReloaded.Tests.csproj -c Release -m:1 \
    -p:BuildInParallel=false -p:UseSharedCompilation=false -p:RestoreDisableParallel=true
tests=Tests/bin/Release/net8.0/HaloReloaded.Tests.dll
dotnet "$tests" --check-mac
dotnet "$tests" --check-mac-ui
dotnet "$tests" --check-sync
dotnet "$tests" --check-menu-ui
dotnet "$tests" --check-controller
python3 macos/release.py "${args[@]}"
dotnet "$tests" --check-mac-images "$RUNNER_TEMP/mac-release" launcher
