# Scrova for Windows

WinUI 3（Windows App SDK、.NET 10、アンパッケージ）の Windows アプリです。
再生情報は GSMTC（Global System Media Transport Controls）から読み、`Scrova.Core` 経由で
Rust コア（`scrova-ffi`）へ繋いで Last.fm へ Scrobble します。

## 構成

- **`Scrova.Core/`**（`net10.0`、WinUI 非依存）
  - `Generated/`: `uniffi-bindgen-cs`（`v0.12.1+v0.32.2`）が生成する UniFFI C# バインディング（コミットしない）
  - `ScrovaService`: 再生スナップショットの投入、Now Playing 更新、Last.fm Desktop 認証のポーリング、
    Scrobble 直後・5 分周期・ネットワーク復帰時の `flush`、失敗分リトライ（`retry_failed`）を束ねる
  - `DpapiSessionStore`: Session Key を `ProtectedData`（`DataProtectionScope.CurrentUser`）で暗号化して
    `%LOCALAPPDATA%\Scrova\lastfm-session.bin` に保存（テストでは `InMemorySessionStore` に差し替え）
  - SQLite キューは `%LOCALAPPDATA%\Scrova\scrova.sqlite` に保存
  - `StartupRegistration`: アンパッケージ向けに `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` へ
    `--minimized` 付きで登録・解除
- **`Scrova.Core.Tests/`**（`net10.0`、xUnit）
  - ホスト向け `scrova_ffi` 共有ライブラリ（macOS の `libscrova_ffi.dylib` など）を読み込み、
    ネットワーク無しで Scrobble 判定・キュー永続化・認証フローを検証できる
- **`Scrova/`**（`net10.0-windows10.0.26100.0`、WinUI 3）
  - `Playback/MediaSessionObserver.cs`: GSMTC の監視とスナップショット発行
  - `MainWindow`: Now Playing、アートワーク、Scrobble までの残り時間・達成表示、送信待ち / 失敗件数と
    リトライ、最近の Scrobble 一覧、システムトレイ常駐（`H.NotifyIcon.WinUI`）
  - `SettingsWindow`: Last.fm サインイン / サインアウト、送信待ちの即時送信・失敗再送、サインイン時自動起動

## GSMTC（再生中の曲の取得）

`Scrova/Playback/MediaSessionObserver.cs` が `Windows.Media.Control` の
`GlobalSystemMediaTransportControlsSessionManager` を購読し、Windows が「現在」とみなす
セッション（無ければ再生中のもの、それも無ければ先頭のもの）を追いかけて
`MediaSessionSnapshot`（曲名・アーティスト・アルバム・アルバムアーティスト・アプリ・再生状態・位置・長さ・アートワーク）を発行する。

- システムのメディアコントロールに登録するアプリ（Spotify、ブラウザ、メディア プレーヤーなど）は
  すべて対象で、アプリでの絞り込みはしない
- イベントは任意のスレッドで来るので、読み取りは 1 本の直列リフレッシュにまとめ、
  スナップショットはバックグラウンドスレッドのまま `ScrovaService.HandlePlayback` へ渡す
  （ウィンドウをトレイに隠していても Scrobble を継続するため）
- タイムラインをシークや状態変化のときにしか送らないアプリが多いので、再生中は 1 秒ごとに位置を推定して更新する
- アートワークはメタデータ変化時にセッションのサムネイル（`Thumbnail`）を読んで `byte[]` で持つ。
  空・8 MB 超・読めないものは捨てて音符アイコンを出す
- アプリ名はパッケージアプリなら表示名（例: Apple Music）、それ以外は AUMID から推定（`Spotify.exe` → Spotify）。
  `…!App` のように意味のある名前が取れないときは再生状態だけを出す

## 画面と常駐

- **タイトルバー**: システム描画のまま、`AppWindow.TitleBar.PreferredTheme` をコンテンツの
  `ActualTheme`（ライト / ダーク）に合わせ、テーマ変更時にも追従する（`TitleBarTheming.cs`）
- **システムトレイ常駐**: `H.NotifyIcon.WinUI` の `TaskbarIcon` を置き、メインウィンドウの閉じるボタンでは
  終了せず非表示にしてバックグラウンドで Scrobble を続ける。トレイの左クリックまたはメニューの
  「Open Scrova」で再表示、「Quit Scrova」で終了する
- **スタートアップ**: 設定の「Start at sign-in」を有効にすると HKCU の `Run` キーに `--minimized` 付きで
  登録され、サインイン時はトレイに最小化したまま起動する
- **設定**: メインウィンドウ右下の「Settings」ボタン（または Ctrl+,）やトレイメニューから `SettingsWindow` を開く。
  Last.fm のサインイン（ブラウザで承認すると自動で検知）、送信待ちの即時送信・失敗分リトライ、スタートアップ設定を行える

## 前提（2026-11-08 に確認した環境）

- Visual Studio 2026 Community 18.11（ワークロード: C++ によるデスクトップ開発、.NET デスクトップ開発、
  WinUI アプリケーション開発 / Windows App SDK C# サポート）
  - MSVC 14.51（`cl.exe` は PATH に無くてよい。cargo / cc-rs が vswhere 経由で見つける）
  - Windows SDK 10.0.26100
- .NET SDK 10.0.403（macOS / Linux では Nix devShell が `dotnet-sdk_10` を提供）
- Rust stable（Windows では `x86_64-pc-windows-msvc`）

## Rust バインディング生成

バインディングは Apple / Android と同じくコミットせず、ビルド前に生成します。
ジェネレーターには `uniffi-bindgen-cs`（`v0.12.1+v0.32.2`）を `target/tools/` にローカル固定インストールして使います。

Windows（`scrova_ffi.dll` のビルドと C# バインディング生成をまとめて実行）:

```powershell
# Debug（既定ターゲット: x86_64-pc-windows-msvc）
.\scripts\build-windows-bindings.ps1 -Debug

# Release / ARM64 の例
.\scripts\build-windows-bindings.ps1
.\scripts\build-windows-bindings.ps1 -Debug -Target aarch64-pc-windows-msvc
```

macOS / Linux（`Scrova.Core.Tests` 用にホスト cdylib とバインディングを生成）:

```sh
direnv exec . scripts/build-windows-bindings.sh --debug
direnv exec . dotnet test apps/windows/Scrova.Core.Tests
```

## Last.fm API キーの注入

Apple の `Secrets.xcconfig`・Android の `local.properties` と同様、API キーはリポジトリに含めません。
`apps/windows/Scrova/Secrets.example.props` を `apps/windows/Scrova/Secrets.props`（git 管理外）へコピーして
`LastfmApiKey` と `LastfmSharedSecret` を記入します（環境変数 `SCROVA_LASTFM_API_KEY` /
`SCROVA_LASTFM_SHARED_SECRET` や `-p:LastfmApiKey=...` でも渡せます）。
未設定のままでもビルドは通り、Last.fm サインインだけが無効になります。

## ビルドと実行（Windows）

```powershell
.\scripts\build-windows-bindings.ps1 -Debug
cd apps\windows\Scrova
dotnet build            # 既定は x64。ARM64 は -p:Platform=ARM64
dotnet run
```

- `Scrova.csproj` が `target\<rust-target>\<profile>\scrova_ffi.dll` を実行ファイルと同じディレクトリへコピーします
- アンパッケージ（`WindowsPackageType=None`）かつ `WindowsAppSDKSelfContained=true` なので、
  Windows App SDK ランタイムをインストールせずに `bin/` から起動できる
- Visual Studio では `Scrova.csproj` を直接開けばよい

## 未検証事項（Windows 実機確認待ち）

Rust 接続・WinUI 配線は macOS 上で実装したため、`Scrova.Core` / `Scrova.Core.Tests` のビルドとテストは
macOS 上で確認済みですが、以下は Windows 実機での確認がまだ残っています。

- `scripts/build-windows-bindings.ps1` および `apps/windows/Scrova/Scrova.csproj` の Windows 上でのビルド・起動
- `H.NotifyIcon.WinUI` のトレイアイコン表示・右クリックメニュー・閉じるで非表示にする挙動
- `DpapiSessionStore` の実機での暗号化保存・復元、`StartupRegistration` による HKCU Run 起動（`--minimized`）
- 実 Last.fm API でのサインイン・Now Playing・Scrobble 送信と GSMTC 実機疎通
