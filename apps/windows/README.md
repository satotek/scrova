# Scrova for Windows

WinUI 3（Windows App SDK、.NET 10、アンパッケージ）の Windows アプリです。
再生情報は GSMTC（Global System Media Transport Controls）から読み、`Scrova.Core` 経由で
Rust コア（`scrova-ffi`）へ繋いで Last.fm と ListenBrainz へ Scrobble します。

## 構成

- **`Scrova.Core/`**（`net10.0`、WinUI 非依存）
  - `Generated/`: `uniffi-bindgen-cs` が生成する UniFFI C# バインディング（コミットしない）
  - `ScrovaService`: アプリが使う窓口。再生スナップショットの投入、Now Playing 更新、Scrobble のタイミングを受け持ち、次の 3 つを束ねる
    - `LastfmAccountController`: Last.fm Desktop 認証（承認待ちのポーリング）とセッション
    - `ListenBrainzAccountController`: ListenBrainz のトークンの検証と保存
    - `QueueFlusher`: Scrobble 直後・5 分周期・ネットワーク復帰時の `flush`、失敗分リトライ（`retry_failed`）
  - `DpapiSessionStore`: Last.fm の Session Key と ListenBrainz のトークンを `ProtectedData`
    （`DataProtectionScope.CurrentUser`）で暗号化し、`%LOCALAPPDATA%\Scrova` の `lastfm-session.bin` と
    `listenbrainz-session.bin` に保存（テストではメモリ上の実装に差し替え）
  - SQLite キューは `%LOCALAPPDATA%\Scrova\scrova.sqlite` に保存
  - `StartupRegistration`: アンパッケージ向けに `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` へ
    `--minimized` 付きで登録・解除
  - `PageNotice` / `QueueSummary` / `ScrobbleAge` / `ScrobbleProgressReading`: 画面に何を出すかの判断。ページは描画だけを行う
  - `CoreText`: Core が画面へ渡す文言。英語を内蔵し、起動時にアプリが OS の言語へ差し替える
  - `ArtworkKey`: アートワークキャッシュのファイル名（Apple 版と同じキー）
  - `AppLog`: 握りつぶした例外を記録する小さなローテーションログ
- **`Scrova.Core.Tests/`**（`net10.0`、xUnit）
  - ホスト向け `scrova_ffi` 共有ライブラリ（macOS の `libscrova_ffi.dylib` など）を読み込み、
    ネットワーク無しで Scrobble 判定・キュー永続化・認証フローを検証できる
- **`Scrova/`**（`net10.0-windows10.0.26100.0`、WinUI 3）
  - `Playback/MediaSessionObserver.cs`: GSMTC の監視とスナップショット発行
  - `AppServices`: GSMTC の監視と Rust コアを、表示中のページやトレイ格納と無関係に持ち続ける
  - `MainWindow`: 唯一のウィンドウ。タイトルバー、タブ（`SelectorBar`）、システムトレイ常駐（`H.NotifyIcon.WinUI`）
  - `Pages/NowPlayingPage`: アートワーク、Scrobble 位置の目盛り付き進行バー、残り時間・達成表示、最後の Scrobble
  - `Pages/HistoryPage`: 端末内の全履歴（50 件ずつ読み込み）と、送信待ち / 未送信の件数・即時送信・再試行
  - `Pages/SettingsPage`: Last.fm / ListenBrainz のアカウント、Scrobble のタイミング、サインイン時自動起動、バージョン
    （`CommunityToolkit.WinUI.Controls.SettingsControls`）
  - `ArtworkCache`: 再生中に見えたアートワークを縮小保存し、履歴の行で使う
  - `Strings/`: 英語と日本語の文言（後述）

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

- **ウィンドウ**: 400×720 epx を既定とする縦長の 1 枚だけで、作業領域からはみ出さないように収める（`WindowSizing.cs`）。
  「再生中」「履歴」「設定」のタブで切り替える
- **タイトルバー**: WinAppSDK の `TitleBar` をコンテンツ側に置き、キャプションボタンだけがシステム描画。
  その配色は `AppWindow.TitleBar.PreferredTheme` をコンテンツの `ActualTheme` に合わせて追従させる（`TitleBarTheming.cs`）
- **システムトレイ常駐**: `H.NotifyIcon.WinUI` の `TaskbarIcon` を置き、メインウィンドウの閉じるボタンでは
  終了せず非表示にしてバックグラウンドで Scrobble を続ける。トレイの左クリックまたはメニューの
  「Scrovaを開く」で再表示、「Scrovaを終了」で終了する
- **スタートアップ**: 設定の「サインイン時に起動」を有効にすると HKCU の `Run` キーに `--minimized` 付きで
  登録され、サインイン時はトレイに最小化したまま起動する
- **設定**: 「設定」タブのほか、Ctrl+, やトレイメニューの「設定…」からも開く
- **アイコン**: `Assets/Scrova.ico` を exe、ウィンドウ、トレイで共用する

## 文言と言語

表示言語は OS に従う（英語と日本語）。文言は `Scrova/Strings/{en-US,ja-JP}/Resources.resw` にあり、
XAML は `x:Uid`、コードは `Localized` から参照する。日本語は macOS / iOS / Android 版に同じ文があればそれに揃える。

`Core` で始まるキーは `Scrova.Core/CoreText.cs` の英語と対になっている。片方だけの変更や訳の漏れは
`LocalizationTests` が検出する。

## 保存するファイル

すべて `%LOCALAPPDATA%\Scrova` に置く。

| パス | 内容 |
|---|---|
| `scrova.sqlite` | 履歴と送信キュー |
| `lastfm-session.bin` / `listenbrainz-session.bin` | DPAPI で暗号化した認証情報 |
| `settings.json` | Scrobble のタイミング |
| `Artwork\*.jpg` | 履歴用の縮小アートワーク（長辺 120 px）。最近使った 500 件だけ残す。消しても古い行が音符アイコンになるだけ |
| `logs\scrova.log` | 例外の種類とメッセージ。1 MB で `scrova.log.1` に回し、古い 1 世代だけ残す |

ログには URL のクエリ、トークン、セッションキー、`Authorization` の値を書かない（`LogRedaction` が書き込み前に取り除く）。

## 前提（2026-11-08 に確認した環境）

- Visual Studio 2026 Community 18.11（ワークロード: C++ によるデスクトップ開発、.NET デスクトップ開発、
  WinUI アプリケーション開発 / Windows App SDK C# サポート）
  - MSVC 14.51（`cl.exe` は PATH に無くてよい。cargo / cc-rs が vswhere 経由で見つける）
  - Windows SDK 10.0.26100
- .NET SDK 10.0.403（macOS / Linux では Nix devShell が `dotnet-sdk_10` を提供）
- Rust stable（Windows では `x86_64-pc-windows-msvc`）

## Rust バインディング生成

バインディングは Apple / Android と同じくコミットせず、ビルド前に生成します。
ジェネレーターには `uniffi-bindgen-cs` を `target/tools/` にローカル固定インストールして使います。
版は `scripts/uniffi-bindgen-cs-version.txt` で決めます。

Windows（`scrova_ffi.dll` のビルドと C# バインディング生成をまとめて実行。ARM64 の PC でも既定は x64）:

```powershell
# Debug（既定ターゲット: x86_64-pc-windows-msvc）
.\scripts\build-windows-bindings.ps1 -Debug

# Release / ARM64 の例
.\scripts\build-windows-bindings.ps1
.\scripts\build-windows-bindings.ps1 -Debug -Target aarch64-pc-windows-msvc
```

macOS / Linux（`Scrova.Core.Tests` 用に、実行中のホスト向けの cdylib とバインディングを生成）:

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

## 実機での確認状況

x64 の実機で、ビルドと起動、Last.fm へのサインイン、DPAPI での保存と復元、トレイ常駐、
スタートアップ登録（HKCU Run）を確認済みです。残っている確認事項は `docs/roadmap.md` の Phase 5 にあります。
