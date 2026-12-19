# Third-Party Notices and Attributions

CoreSpec incorporates or redistributes the following third-party and shared components. Each component remains subject to its own license terms.

## 1. .NET 6.0 Runtime & Windows Desktop Libraries

- **Project**: Microsoft .NET 6.0 (`net6.0-windows`, self-contained `win-x64` runtime)
- **Copyright**: Copyright (c) .NET Foundation and Contributors
- **License**: MIT License
- **Upstream**: https://github.com/dotnet/runtime

## 2. Microsoft.Web.WebView2

- **Package**: `Microsoft.Web.WebView2` `1.0.4370.26`
- **Copyright**: Copyright (c) Microsoft Corporation
- **License**: Microsoft WebView2 SDK License (BSD-style redistribution terms for `WebView2Loader.dll` and managed wrapper assemblies; system WebView2 Runtime is provided by Windows / Microsoft Edge)
- **Upstream**: https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26

## 3. LixingComponents Web & LixingDesign

- **Version**: `0.3.4` (Git commit `2294ab0f9da0138c1c1c90c9bc5aa87a834c1c81`, locked via `release.json` SHA-256 manifests)
- **Locations**: `ui/vendor/lixing-components/` and `ui/vendor/lixing-design/`
- **Copyright**: Copyright (c) 2026 Cormor
- **License**: SimRacingOverlay Non-Commercial Source-Available License 1.0 (full text preserved in [ui/vendor/lixing-components/NOTICE.txt](ui/vendor/lixing-components/NOTICE.txt))

## 4. Lixing Release Signing Certificate

- **Artifact**: `assets/release-certificate.cer` (embedded public X.509 certificate only; private key is never included in source or distribution)
- **SHA-256 Fingerprint**: `18433d307b60c6962508c20e35e36206851bf69e2683a24fa43b2ec689ae69ca`
- **Purpose**: Public trust anchor used by `CoreSpec.Control.ReleaseUpdateService` to verify RSA-3072 PKCS#1 SHA-256 signatures on official GitHub Release update manifests (`lixing-update-manifest.json` / `lixing-update-manifest.sig`).

## 5. Support Development Visual Assets

- **Locations**: `ui/assets/support/alipay-code.png`, `ui/assets/support/alipay-marks.png`, `ui/assets/support/wechat-code.png`, `ui/assets/support/wechat-marks.png`
- **Origin**: Derived from SimRacingOverlay commit `92aa10bff165ba89f7481654c143c99fb0757fcb` (`assets/support/`)
- **Copyright**: Copyright (c) 2026 Cormor
- **License**: SimRacingOverlay Non-Commercial Source-Available License 1.0 (voluntary user donation assets; retained unchanged in official distributions).
