# Scrova

Cross-platform music scrobbler for Last.fm. The scrobbling logic is written once
in Rust; each platform observes playback with its native APIs and provides a
native UI.

Status: early development. macOS and iOS scrobble Apple Music; Android and
Windows are in progress.

| Platform | Playback source | UI | Status |
|---|---|---|---|
| macOS | Music.app via Apple Events | SwiftUI menu bar app | in progress |
| iOS | MediaPlayer / MusicKit | SwiftUI | in progress |
| Android | MediaSession | Jetpack Compose | in progress |
| Windows | GSMTC | WinUI 3 | scaffold |

## Layout

```text
crates/
  scrova-core/           scrobble engine and domain model (no I/O)
  scrova-storage/        SQLite submission queue
  scrova-lastfm/         Last.fm API client
  scrova-ffi/            UniFFI bindings (Swift / Kotlin)
  uniffi-bindgen-swift/  binding generator used by the build script
apps/apple/
  ScrovaKit/             Swift package wrapping the Rust core (XCFramework)
  macOS/                 menu bar app
  iOS/                   iPhone and iPad app
  Shared/                views shared by the Apple apps
apps/android/            Jetpack Compose app
apps/windows/            WinUI 3 app (scaffold)
docs/                    architecture, platform notes, roadmap, research
scripts/build-apple.sh   builds ScrovaFFI.xcframework and Swift bindings
scripts/build-android.sh builds the Android library and Kotlin bindings
```

See [docs/architecture.md](docs/architecture.md),
[docs/platform-capabilities.md](docs/platform-capabilities.md) and
[docs/roadmap.md](docs/roadmap.md).

## Development

Requirements: Nix with flakes and direnv, Xcode 27. Windows builds need
Visual Studio 2026 with the Windows App SDK workload and .NET 10; see
[apps/windows/README.md](apps/windows/README.md).

```sh
direnv allow                       # Rust toolchain with Apple targets, xcodegen
cargo test                         # Rust tests
scripts/build-apple.sh             # XCFramework + Swift bindings (add --debug for a faster build)
(cd apps/apple/ScrovaKit && swift test)
```

Last.fm API credentials are not committed. Copy
`apps/apple/Config/Secrets.example.xcconfig` to `Secrets.xcconfig` and fill in
your own key from <https://www.last.fm/api/account/create>.

## Releases

Release artifacts are built by GitHub Actions from `v*` tags.
See [docs/release.md](docs/release.md) for the tag flow, the artifacts each
platform produces, how to install unsigned builds, and the signing secrets to
add later.

## License

Licensed under either of [Apache License, Version 2.0](LICENSE-APACHE) or
[MIT license](LICENSE-MIT) at your option.
