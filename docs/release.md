# Scrova リリース手順

最終更新: 2026-12-07

配布物は GitHub Actions だけで作る。Apple Developer Program、Play Console、
Android の署名鍵がまだ無くても、タグを push すれば ad-hoc / unsigned /
debug 鍵の成果物ができる。署名用の secrets を後から追加すると、同じ
ワークフローが自動で正式な署名に切り替わる。

Windows は開発中で、リリース対象に含めていない。

## 1. リリースを切る

CI が通っている `main` でタグを作る。タグ名がそのままバージョンになる
（`v` は除く）。

```sh
git tag v0.1.0
git push origin v0.1.0
```

`Release` ワークフローが macOS / iOS / Android を並行してビルドし、
最後に draft の GitHub Release へ成果物を添付する。内容を確認してから
手動で publish する。

バージョンはタグから `MARKETING_VERSION`（Apple）と `versionName`
（Android）に入る。ビルド番号は `github.run_number` を
`CURRENT_PROJECT_VERSION` / `versionCode` に使い、リリースのたびに増える。

### ドライラン

Actions → Release → Run workflow に `0.1.0` のようなバージョンを入れて
実行する。成果物は workflow の artifact として残るが、Release は作られない。

## 2. 成果物

| ファイル | 内容 |
|---|---|
| `Scrova-<version>-macOS.dmg` | アプリと `/Applications` へのリンク |
| `Scrova-<version>-macOS.zip` | `Scrova.app` をそのまま zip にしたもの |
| `Scrova-<version>-iOS-unsigned.ipa` | 署名なしの IPA |
| `Scrova-<version>-android.apk` | サイドロード用 APK |
| `Scrova-<version>-android.aab` | Play Console 用 AAB |
| `SHA256SUMS` | 全ファイルの SHA-256 |

## 3. インストール

### macOS（Developer ID 署名なし）

ad-hoc 署名なので Gatekeeper が初回起動を止める。

1. DMG を開き、Scrova を Applications へ移す。
2. アプリを右クリック →「開く」で一度だけ許可する。
   または `xattr -dr com.apple.quarantine /Applications/Scrova.app`。
3. それでも開けない場合はシステム設定 → プライバシーとセキュリティで
   「このまま開く」を選ぶ。

署名と notarization の secrets が設定済みなら、この手順は不要で普通に
ダブルクリックできる。

### iOS（署名なし IPA）

そのままではインストールできない。AltStore、Sideloadly、Xcode の
free provisioning などで自分の証明書で再署名する。無料の Apple ID では
7 日で期限が切れる。TestFlight / App Store 配布には有料の
Apple Developer Program が必要。

### Android

APK を端末へ移して開くか、`adb install Scrova-<version>-android.apk`。
提供元不明のアプリを許可する必要がある。

keystore の secrets が未設定の間は **debug 鍵**で署名される。動作確認は
できるが、後から正式な鍵で署名したビルドへ上書きインストールできない。
移行するときは一度アンインストールする（ログイン情報と送信待ちキューは
消える）。配布用には必ず keystore を設定する。

## 4. 後から追加する secrets

すべて GitHub の Settings → Secrets and variables → Actions に登録する。
値はログに出さない。ワークフローは secrets の有無だけを見て署名方法を
切り替える。

### Last.fm の API キー（最初に設定する）

| Secret | 値 |
|---|---|
| `LASTFM_API_KEY` | Last.fm の API アカウントの API key |
| `LASTFM_SHARED_SECRET` | 同じアカウントの Shared secret |

ストアのアカウントと違って無料で取れ、これが無いと配布した版で Last.fm に
ログインできない。ワークフローは Apple では `apps/apple/Config/Secrets.xcconfig`、
Android では `apps/android/local.properties` をビルド前に書き出す。未設定でも
ビルドは通り、job summary に警告が出る。

Shared secret はアプリのバイナリに入るので、配布物から取り出せる。Last.fm の
Desktop 認証はこの前提の仕組みで、漏れても困るのは API の利用枠だけ
（ユーザーの Session Key とは別物）。

### macOS の Developer ID 署名と notarization

Apple Developer Program に加入したあと、必要なものを揃える。

1. Xcode の Accounts か developer.apple.com で **Developer ID Application**
   証明書を作る。
2. キーチェーンアクセスで証明書と秘密鍵を選び、「書き出す」で
   `.p12` にする（パスワードを設定）。
3. `.p12` を base64 にする。

   ```sh
   base64 -i DeveloperID.p12 | pbcopy   # macOS
   base64 -w0 DeveloperID.p12           # Linux
   ```

4. 次の secrets を登録する。5 つすべてが揃ったときだけ Developer ID 署名と
   notarization が有効になる。

| secret | 値 |
|---|---|
| `MACOS_CERTIFICATE_P12` | `.p12` の base64 |
| `MACOS_CERTIFICATE_PASSWORD` | `.p12` の書き出しパスワード |
| `APPLE_TEAM_ID` | developer.apple.com の Team ID（10 文字） |
| `APPLE_ID` | notarization に使う Apple ID |
| `APPLE_APP_PASSWORD` | Apple ID の app-specific password |

app-specific password は <https://account.apple.com> の「サインインと
セキュリティ」→「App 用パスワード」で作る。Apple ID の本パスワードは
使わない。

ワークフローは一時キーチェーンへ `.p12` を import し、`Developer ID
Application` で hardened runtime と `macOS/Scrova.entitlements` を付けて
署名する。その後 `notarytool` で app と DMG を notarize し、staple する。

### Android の upload key

Play Console に登録する upload key を作る。リポジトリの外で管理し、
失くさないようバックアップする。

```sh
keytool -genkeypair -v \
  -keystore scrova-upload.jks \
  -alias scrova \
  -keyalg RSA -keysize 4096 -validity 10000
```

base64 にして secrets へ登録する。

```sh
base64 -i scrova-upload.jks | pbcopy   # macOS
base64 -w0 scrova-upload.jks           # Linux
```

| secret | 値 |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | `.jks` の base64 |
| `ANDROID_KEYSTORE_PASSWORD` | keystore のパスワード |
| `ANDROID_KEY_ALIAS` | `keytool` で付けた alias |
| `ANDROID_KEY_PASSWORD` | 鍵のパスワード |

`ANDROID_KEYSTORE_BASE64` があるとワークフローが一時ファイルへ展開し、
Gradle が `release` signingConfig を使う。無い場合は debug 鍵へ落ちる。

ローカルで署名付きリリースを作るときは、同じ値を Gradle プロパティか
環境変数で渡す。

```sh
cd apps/android
./gradlew :app:assembleRelease \
  -PkeystorePath=/path/to/scrova-upload.jks \
  -PkeystorePassword=... -PkeyAlias=scrova -PkeyPassword=...
```

`ANDROID_KEYSTORE_PATH` などの環境変数でもよい。
