# Scrova ロードマップ

最終更新: 2026-12-15

当面のゴールは **macOS で Apple Music の再生を取得し、Last.fm に Scrobble できる最小の縦断実装**。
iOS はその直後に着手し、Android / Windows は FFI 境界を壊さないことだけを意識して後回しにする。

## Phase 0 — 基盤（完了）

- [x] Cargo workspace、Nix devShell（iOS ターゲット入りの Rust）
- [x] `scrova-core`: ドメインモデルと Scrobble 判定エンジン、単体テスト
- [x] `scrova-ffi`: UniFFI で `Scrova` オブジェクトを公開
- [x] `scripts/build-apple.sh`: XCFramework と Swift バインディング生成
- [x] `apps/apple/ScrovaKit`: Swift Package。macOS で Swift→Rust のテストが通り、iOS / iOS Simulator 向けにビルドできる
- [x] 調査: Last.fm API、macOS Music.app（`docs/research/`）

## Phase 1 — Rust Core の完成

- [x] `scrova-lastfm`: 署名、Desktop 認証、`updateNowPlaying`、`scrobble`（50 件バッチ）、`getRecentTracks`
- [x] `scrova-storage`: SQLite 送信キュー、状態遷移、クラッシュ復旧
- [x] `scrova-ffi`: エンジン・キュー・クライアントを束ねる
  - `handle_playback_event` → Scrobble を即キュー永続化
  - `update_now_playing` / `flush`（async）: ネイティブ側が呼ぶ。iOS のバックグラウンドタスクからも呼べる
  - `begin_authorization` / `complete_authorization`、Session Key はネイティブから注入
- [x] 非 JSON の HTTP エラー（502 の HTML など）を再送対象にする
- [x] Mock Playback Observer（`scrova-replay` CLI で再生ログを流してエンジンを検証）
- [x] Last.fm 実 API での疎通確認（ログイン、Now Playing、Scrobble）
- [ ] 不確定再送（送信後に応答を受け取れなかった場合）で重複するかを実測

## Phase 2 — macOS（最初のリリース候補）

- [x] SwiftUI メニューバーアプリ（`MenuBarExtra`、`LSUIElement`、XcodeGen）
- [x] `MusicObserver`: `com.apple.Music.playerInfo` 通知 + Apple Events ポーリング
  - Music.app 未起動時に Apple Event で起動させない
  - スリープ前に `Paused` を送り、復帰後に再取得
- [x] Last.fm ログイン（ブラウザで承認すると自動で検知 → Session Key を Keychain へ）
- [x] Now Playing / Scrobble 送信、送信待ち件数と最近の Scrobble の表示
- [x] ログイン時自動起動（`SMAppService.mainApp`）
- [x] 実機での通し確認（Automation 許可ダイアログ、sandbox 下での曲情報の読み取り、実 API への送信）
  - sandbox 下では `current track` を変数に入れると -10004 になるため、毎回 `… of current track` で読む
- [x] 配布形態の決定: Developer ID + notarization、GitHub Releases で配布（`docs/release.md`）
  - Apple Developer Program 登録までは ad-hoc 署名で出す

## Phase 3 — iOS

- [x] SwiftUI アプリ、ScrovaKit 共有（`apps/apple/Shared/`）
- [x] フォアグラウンド中のライブ監視（`MPMusicPlayerController.systemMusicPlayer`）、バックグラウンド移行時に時計を止める
- [x] アプリを離れていた時間を、戻ったときに再生位置で精算する
- [ ] 履歴復旧
  - [x] ライブラリ曲: `MPMediaItem.playCount` / `lastPlayedDate` の差分（起動時と `BGAppRefreshTask`）
  - [ ] 実機で `lastPlayedDate` の更新タイミングを確かめる
  - [x] 他デバイス分: `MusicRecentlyPlayedRequest`（再生日時なし → 推定として送信）
- [x] `BGAppRefreshTask` で履歴復旧と `flush()`
- [x] 実機での通し確認（ログイン、ライブ監視、Scrobble 送信）
- [x] アルバムアートと Scrobble までの残り時間の表示（macOS / iOS 共通）
- [x] Scrobble 履歴・設定 UI
- [x] 送信に失敗した Scrobble の表示と手動再送
- [x] 通信復帰時の自動送信（`NWPathMonitor`）
- [x] アプリアイコン、アプリ全体のアクセントカラー、Privacy Manifest
- [x] アートワークのデコードとサムネイル生成をメインスレッドから外す
- [x] Swift / Rust のビルドとテストを回す CI
- [x] 日本語ローカライズ（Apple は `ja.lproj`、Android は `values-ja`）
- [ ] Dynamic Type の最大サイズでのレイアウト確認と調整

## Phase 4 — Android

- [x] `scrova-ffi` の Kotlin バインディング（`cdylib`、`scripts/build-android.sh`）
- [x] `NotificationListenerService` + `MediaSessionManager` で複数アプリを監視
- [x] Jetpack Compose / Material 3（Apple 版と同じ構成: アート、Scrobble の印つきシークバー、履歴カード）
- [x] Last.fm ログイン（Custom Tabs + 自動検知）、Keystore での Session Key 保存、WorkManager での送信
- [x] 実機での通し確認（Pixel 11 / Android 17、YouTube Music）
- [ ] タスク一覧から消したあと・再起動後・Doze 中も監視が続くか
- [ ] Spotify、Apple Music など他のプレイヤーのメタデータと位置の質
- [ ] 同じ曲を別アプリや別端末で聴いたときの重複

## Phase 5 — Windows

- [x] Rust FFI の Windows ビルド（`x86_64-pc-windows-msvc`）
- [x] WinUI 3 の最小雛形（unpackaged、.NET 10、Windows App SDK）
- [x] カバーアート表示、設定ウィンドウ、タイトルバーのテーマ追従
- [x] C# バインディング: `uniffi-bindgen-cs`（版は `scripts/uniffi-bindgen-cs-version.txt`、library mode、`scripts/build-windows-bindings.{sh,ps1}`）
- [x] `Scrova.Core`（WinUI 非依存の net10.0）と、macOS 上で Rust コアに対して回る `Scrova.Core.Tests`
- [x] `GlobalSystemMediaTransportControlsSessionManager` → `Scrova.Core` への接続
  - [x] メディア プレーヤーでの再生表示（曲名・アーティスト・Scrobble までの残り時間）
  - [ ] Spotify / ブラウザ等の実再生で表示を確認
- [x] Windows 実機でのビルドと動作確認（x64）
  - WinUI 画面、Last.fm サインイン、DPAPI での Session Key 保存（再起動後もサインイン維持）
  - システムトレイ常駐（`H.NotifyIcon.WinUI`）、スタートアップ登録（HKCU Run）
- [ ] 起動直後にウィンドウ内容が描画されないことがある（再現条件を調査中）
- [x] ウィンドウサイズを DPI に合わせて換算し、設定ウィンドウの内容がスクロールなしで収まるようにする
  - [ ] 125% 以上の表示スケールで確認
- [x] 1 枚のウィンドウ（再生中 / 履歴 / 設定のタブ）、英語と日本語の表示、履歴のカバー画像、エラーログ
- [ ] ARM64 ビルド、Release ビルドと配布形態

## 将来

- ListenBrainz（宛先別配送状態はキュー設計に織り込み済み）
- `track.love` / `track.unlove`
- Live Activities、Control Center、Shortcuts
