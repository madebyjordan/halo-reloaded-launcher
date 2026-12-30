# Universal Mac launcher

Build from the root of this repository on a Mac with the .NET 8 SDK, Xcode command line tools, Python 3.10+ and `librsvg`. A regular macOS filesystem works. No game checkout or media is required.

```sh
dotnet build Tests/HaloReloaded.Tests.csproj -c Release -m:1 -p:BuildInParallel=false -p:UseSharedCompilation=false
tests=Tests/bin/Release/net8.0/HaloReloaded.Tests.dll
dotnet "$tests" --check-mac
dotnet "$tests" --check-mac-ui
dotnet "$tests" --check-menu-ui
dotnet "$tests" --check-controller
python3 -B macos/test_release.py
python3 macos/release.py --output out/mac-test
dotnet "$tests" --check-mac-images out/mac-test launcher
```

Use a fresh output directory. The default build is ad hoc signed for local testing. The DMG contains one universal host with private arm64 and x86_64 runtimes. The host selects its own architecture on startup. The packaging script checks the mounted bundle, both sets of libraries, and the native host’s headless startup. The last command tests updating a copy of the app and rolling back.

If you also have the two Halo 3 DMGs and checksums in the output directory, substitute the exact game tag for `launcher` in the last command to check those images too. The [Halo 3 repository](https://github.com/madebyjordan/halo-3-reloaded) builds the game. ODST is unavailable on macOS.

## Signing and notarization

For local distribution builds, set `SIGN_IDENTITY` to the Developer ID Application identity used for the launcher and game. Configure a notarytool keychain profile and set `MAC_NOTARY_PROFILE` to its name. Pass `--notarize` to `macos/release.py` to submit the DMG, staple the ticket and verify it before creating the checksum and update pointer.

For the [release workflow](../.github/workflows/launcher-release.yml), configure the `macos-release` environment in **this launcher repository**. Use `MACOS_SIGN_IDENTITY` as the environment variable and store the following values as environment secrets.

- `MAC_CERTIFICATE_P12_BASE64` and `MAC_CERTIFICATE_PASSWORD` for the password-protected Developer ID Application certificate and private key in PKCS#12 format.
- `MAC_NOTARY_KEY_BASE64`, `MAC_NOTARY_KEY_ID` and `MAC_NOTARY_ISSUER_ID` for Apple’s notary service.

Keep signing material out of the checkout. A distribution build requires these values. Pushes and dry runs use ad hoc signing and leave the public update channel alone.

See [publishing a launcher update](../README.md#publishing-a-launcher-update) for the Windows, Linux and Mac release procedure.
