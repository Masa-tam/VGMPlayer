# VGMPlayer

[English](#english)

`libvgmplay` v1.2.0（`vgmplay.dll`, Player C ABI 1.6）を使用した Windows 10/11 x64 向け GUI チップチューンプレイヤー（**VGM / VGZ / S98 / KSS / HES / NSF / SPC / PSF1・MiniPSF** 対応）です。

## 主な機能

- **対応形式**: VGM / VGZ、非圧縮 S98（V3・限定 V1）、KSS（MSX）、HES（内蔵 PSG）、NSF v1（VRC6 / VRC7 / FDS / MMC5 / N163 / Sunsoft 5B 拡張対応）、SPC v0.30（単体）、PSF1 / MiniPSF（依存 `.psflib` の相対パス自動読み込み対応）。複数曲形式は再生中のサブソング切替およびライブラリへのサブソング展開に対応。
- **多言語 UI（日本語 / 英語）**: 起動時に OS の表示言語（`CurrentUICulture`）を自動判定して日本語 / 英語を切り替えます。設定画面からも「自動 / 日本語 / English」を選択可能です。
- **ライブラリ管理**: 元パス参照（コピーなし）、D&D・ファイル/フォルダ再帰登録、ライブラリ更新（変更・欠損・復帰同期）、GD3 / 曲名検索、全 48 チップ + variant（AND / OR）・デュアル構成フィルタ、形式列表示、警告/OPNA/未解析/リンク切れ絞り込み
- **プレイリスト管理**: 複数プレイリスト、重複登録可、D&D による登録＋追加および並び替え、`.m3u` / `.m3u8` インポート・エクスポート（UTF-8 / 相対パス優先、拡張 M3U/M3U8 のサブソング・時間指定対応）
- **音量管理（ラウドネス）**: ITU-R BS.1770-4 / EBU R128 準拠の自動事前解析・キャッシュ（進捗バー・現在解析曲表示、手動再解析／ファイル追加の優先キュー、曲単位 / プレイリスト単位切替可、全チップのコアバージョン込みで自動再解析・破損修復・途中終了後再開対応、目標既定 `-18.0 LUFS`、曲単位オーバーライド可、最大ブースト `+12.0 dB`）、`-1.0 dBTP` True Peak リミッター
- **15 バンドグラフィック EQ**: ISO 2/3 オクターブ（`25 Hz 〜 16 kHz`, `±12 dB`）、手動プリアンプ＋自動ヘッドルーム調整、複数プリセット保存・管理
- **表示 & チップ制御**: SkiaSharp による左右ピークレベルメーター・FFT スペクトラムアナライザー・リアルタイム波形・LUFS 数値表示、チップ別オシロスコープ & ピークホールド/dB メーター、リアルタイム鍵盤表示、`BEFORE`/`AFTER` タップ切替、レジスタ/DAC アクティビティ LED、全 25 コアの Voice 音階・セント・PAN 状態表示（制御対応 7 コアは個別 M/S）および SPC（8 声）・PSF1（24 声）の声別状態・個別 M/S・DRY ピーク表示、**Voice Peak（50/51 コア + SPC/PSF1 対応、Expander 展開時のみ有効化する軽量観測）**、C140 / MultiPCM / SPC / PSF1 の PCM 音程推定・永続キャッシュ・手動補正（実験的機能・設定画面で有効化、既定 OFF。RF5C68/164 は速度・位置表示）、曲別ミキサーバランス保存 & 一括リセット
- **ループ・フェード・外部音色 / ROM**: `AUTO`（VGM ヘッダー `0x7E`/`0x7F` 準拠）/ 回数指定 / 無期限ループ、ループ先頭へ戻って指定秒数フェードアウト、`compat` 既定 / `strict` 切替、OPNA リズム ROM（任意 CRC32 照合）・YMF278B (OPL4) 外部 2 MiB 波形 ROM（任意 CRC32 照合・曲内 `0x84` 自動優先）・YM2413/VRC7 外部音色・標準コア選択
- **その他**: 単曲 WAV 出力（S16/F32、DSP 反映 ON/OFF、チップ別制御反映個別 ON/OFF、自前 RIFF WAV ライター）、WASAPI 出力デバイス・遅延・サンプルレート設定、ダーク/ライトテーマ、グローバルメディアキー、タスクトレイ常駐

## プロジェクト構成

- `src/VGMPlayer.Native`: `libvgmplay` Player C ABI 1.6 P/Invoke バインディング・安全ラッパー（`format_info` / `program_info` / `songs` / `nsf_mix` / `volume` / `pitch` / `pcm` / `peaks` / `open_with_opl4_rom`）
- `src/VGMPlayer.Core`: 再生エンジン、言語設定サービス、リングバッファ、LUFS / EQ / リミッター / FFT、WAV 出力、M3U
- `src/VGMPlayer.Data`: SQLite データベース、ライブラリスキャナー、バックグラウンド LUFS 解析ワーカー
- `src/VGMPlayer.App`: WPF GUI（`VGMPlayer.exe`、日英リソース辞書 `Localization/Strings.*.xaml`）
- `tests/VGMPlayer.Tests`: 単体・統合テスト
- `native/libvgmplay.lock.json`: `libvgmplay` の取得元 URL・バージョン・SHA-256 マニフェスト
- `scripts/fetch-libvgmplay.ps1`: `libvgmplay` ランタイム取得・SHA-256 検証スクリプト

## ビルドと実行

`vgmplay.dll` およびライセンス通知ファイルは Git リポジトリには含めていません。ビルド前に取得スクリプトで `native/win-x64/` へ配置してください（SHA-256 で検証されます）。

```powershell
# 1. libvgmplay ランタイムを取得・検証して native/win-x64/ に配置
powershell -ExecutionPolicy Bypass -File scripts/fetch-libvgmplay.ps1
# （オフライン環境やローカル展開済みフォルダを使う場合）
# powershell -ExecutionPolicy Bypass -File scripts/fetch-libvgmplay.ps1 -LocalDir .\runtime

# 2. ビルド・テスト・公開
dotnet restore VGMPlayer.sln
dotnet build VGMPlayer.sln -c Debug --no-restore
dotnet test tests/VGMPlayer.Tests/VGMPlayer.Tests.csproj -c Debug -p:Platform=x64 --no-build
dotnet publish src/VGMPlayer.App/VGMPlayer.App.csproj -c Release -p:PublishProfile=win-x64
```

Release 公開時は単一ファイル公開（フレームワーク依存 / `win-x64`）として構成されており、マネージド DLL は `VGMPlayer.exe` に統合され、ネイティブ DLL（`vgmplay.dll`・`libSkiaSharp.dll`・`e_sqlite3.dll`）とライセンス文書（`LICENSE`・`THIRD_PARTY_NOTICES.md`・`THIRD_PARTY/libvgmplay/*`・`THIRD_PARTY/SkiaSharp/THIRD-PARTY-NOTICES.txt`）のみが `src/VGMPlayer.App/bin/Release/net10.0-windows/win-x64/publish/` に外部配置されます。GitHub Releases（`v*` タグ）では GitHub Actions がこれらを自動同梱した ZIP と SHA-256 を生成し、[CHANGELOG.md](CHANGELOG.md) の該当バージョンからリリースノートを作成します。

## デバッグビルドでの英語表記確認

Debug ビルド（`#if DEBUG`）では、保存設定を書き換えずに英語 / 日本語表示を検証できる以下の仕組みを備えています。

- **ツールバーの切替ボタン**: 右上に表示される `DBG: EN` / `DBG: JA` ボタンで、起動中の UI を即時切り替え可能（Release ビルドでは非表示）。
- **コマンドライン引数**: `VGMPlayer.exe --lang=en`（または `--lang en` / `/lang:en` / `--lang=ja`）
- **環境変数**: `VGMPLAYER_LANG=en`（または `ja`）

## 動作要件・利用方法・ライセンス

### 利用方法（配布バイナリ）

1. GitHub Releases から `VGMPlayer-v*-win-x64.zip` をダウンロードします（必要に応じて同梱の `.sha256` ファイルでハッシュ値を検証できます）。
2. 任意のフォルダに展開し、`VGMPlayer.exe` を起動します。
3. 現在の配布バイナリはコード署名（Authenticode）なしのため、初回起動時に **Windows Defender SmartScreen** の警告が表示される場合があります。検証には `.sha256` ファイルをご利用ください。

### 動作要件

- Windows 10 22H2+ / 11 (x64)
- **[.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)**（通常の .NET Runtime ではなく **Desktop Runtime** が必要です）
- Microsoft Visual C++ 2015–2022 再頒布可能パッケージ (x64)

### データ保存先・アンインストール

- 設定およびライブラリデータベースは `%LocalAppData%\VGMPlayer\vgmplayer.db` に保存されます（レジストリは使用しません）。データベーススキーマ更新時は移行前の自動バックアップを同フォルダに作成し、設定画面から手動バックアップ作成・フォルダ表示も行えます。
- 登録した元の VGM / VGZ ファイルは変更・コピーしません。
- アンインストールする場合は、展開したフォルダと `%LocalAppData%\VGMPlayer` を削除してください。

### ライセンス

- 変更履歴は [CHANGELOG.md](CHANGELOG.md) を参照してください。
- VGMPlayer 本体は **MIT License**（[LICENSE](LICENSE)）で公開しています。
- 依存ライブラリ（`libvgmplay` / `NAudio` / `Microsoft.Data.Sqlite` / `SkiaSharp` / `SQLitePCLRaw`）のライセンスおよび第三者通知は [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) を参照してください。

---

## English

A Windows 10/11 x64 GUI chiptune player powered by `libvgmplay` v1.2.0 (`vgmplay.dll`, Player C ABI 1.6), supporting **VGM / VGZ, S98, KSS, HES, NSF, SPC, and PSF1 / MiniPSF**.

### Key Features

- **Supported Formats**: VGM / VGZ, uncompressed S98 (V3 & limited V1), KSS (MSX), HES (built-in PSG), NSF v1 (VRC6 / VRC7 / FDS / MMC5 / N163 / Sunsoft 5B expansions), standalone SPC v0.30, and PSF1 / MiniPSF (automatic relative `.psflib` resource loading). Multi-song containers support live subsong switching and expanding subsongs into the library.
- **Bilingual UI (Japanese / English)**: Automatically selects Japanese or English on startup based on the OS UI culture (`CurrentUICulture`), with an `Auto / 日本語 / English` override in Settings.
- **Library Management**: In-place path references (no file copying), drag & drop and recursive folder import, library refresh (change/missing/recovery sync), GD3/title search, 48-chip + variant filtering (AND / OR) and dual-chip filter, format column, plus warnings / OPNA / unanalyzed / missing filters.
- **Playlist Management**: Multiple playlists, duplicate entries allowed, drag & drop import/add and reordering, `.m3u` / `.m3u8` import/export (UTF-8, relative paths preferred, extended M3U/M3U8 subsong and duration metadata supported).
- **Loudness Normalization**: Automatic background ITU-R BS.1770-4 / EBU R128 analysis and caching (progress bar and current track readout, priority queue for manual re-analysis and file additions, global Track / Playlist scope toggle, automatic invalidation on sound core version updates, corrupt cache repair and shutdown resume, default `-18.0 LUFS` target with per-track override, `+12.0 dB` max boost), plus `-1.0 dBTP` True Peak limiter.
- **15-Band Graphic EQ**: ISO 2/3-octave (`25 Hz – 16 kHz`, `±12 dB`), manual preamp with automatic headroom compensation, and preset management.
- **Visualizers & Chip Control**: SkiaSharp stereo peak meter, FFT spectrum analyzer, real-time waveform, LUFS readout, per-chip oscilloscope and peak-hold/dB meter, real-time piano keyboard, `BEFORE`/`AFTER` tap toggle, register/DAC activity LEDs, 25-core Voice note/cents/PAN monitor (7 cores with per-voice Mute/Solo) plus SPC (8-voice) and PSF1 (24-voice) state, Mute/Solo, and DRY peak metering, **Voice Peak metering (50/51 cores plus SPC/PSF1, lazily enabled only while the channel expander is open)**, C140 / MultiPCM / SPC / PSF1 sample pitch estimation with persistent cache and manual override (experimental opt-in in Settings, disabled by default; RF5C68/164 rate/position readout), per-track saved chip balance and one-click reset.
- **Loops, Fade & External Banks / ROM**: `AUTO` (VGM header `0x7E`/`0x7F`) / fixed repeat / unbounded loops, loop-wrap fade-out, `compat` (default) / `strict` toggle, OPNA rhythm ROM (optional CRC32 check), YMF278B (OPL4) external 2 MiB wave ROM (optional CRC32 check; embedded `0x84` ROMs are automatically preserved), YM2413/VRC7 external banks, and standard core selection.
- **Utilities**: Single-track WAV export (S16/F32, optional DSP and per-chip controls, custom RIFF WAV writer), WASAPI output device/latency/sample-rate settings, dark/light themes, global media keys, and system tray support.

### Project Structure

- `src/VGMPlayer.Native`: `libvgmplay` Player C ABI 1.6 P/Invoke bindings and safe wrappers (`format_info` / `program_info` / `songs` / `nsf_mix` / `volume` / `pitch` / `pcm` / `peaks` / `open_with_opl4_rom`)
- `src/VGMPlayer.Core`: Playback engine, language service, ring buffer, LUFS / EQ / limiter / FFT, WAV writer, M3U codec
- `src/VGMPlayer.Data`: SQLite database, library scanner, background LUFS analysis worker
- `src/VGMPlayer.App`: WPF GUI (`VGMPlayer.exe`, bilingual dictionaries under `Localization/Strings.*.xaml`)
- `tests/VGMPlayer.Tests`: Unit and integration tests
- `native/libvgmplay.lock.json`: Pinned `libvgmplay` release version, URL, and SHA-256 manifest
- `scripts/fetch-libvgmplay.ps1`: `libvgmplay` download and SHA-256 verification script

### Build & Run

`vgmplay.dll` and its extracted license notices are not tracked in Git. Fetch them into `native/win-x64/` before building (SHA-256 verified):

```powershell
# 1. Fetch and verify the pinned libvgmplay runtime
powershell -ExecutionPolicy Bypass -File scripts/fetch-libvgmplay.ps1
# (Or install from an already-extracted local folder)
# powershell -ExecutionPolicy Bypass -File scripts/fetch-libvgmplay.ps1 -LocalDir .\runtime

# 2. Build, test, and publish
dotnet restore VGMPlayer.sln
dotnet build VGMPlayer.sln -c Debug --no-restore
dotnet test tests/VGMPlayer.Tests/VGMPlayer.Tests.csproj -c Debug -p:Platform=x64 --no-build
dotnet publish src/VGMPlayer.App/VGMPlayer.App.csproj -c Release -p:PublishProfile=win-x64
```

Release builds produce a framework-dependent single-file `VGMPlayer.exe` (`win-x64`) alongside native libraries (`vgmplay.dll`, `libSkiaSharp.dll`, `e_sqlite3.dll`) and license notices (`LICENSE`, `THIRD_PARTY_NOTICES.md`, `THIRD_PARTY/libvgmplay/*`, `THIRD_PARTY/SkiaSharp/THIRD-PARTY-NOTICES.txt`) under `src/VGMPlayer.App/bin/Release/net10.0-windows/win-x64/publish/`. GitHub Actions packages these with a `.sha256` checksum on `v*` tag releases and populates the release notes from [CHANGELOG.md](CHANGELOG.md).

### Testing English UI in Debug Builds

Debug builds (`#if DEBUG`) include temporary overrides that do not alter saved settings:

- **Toolbar button**: `DBG: EN` / `DBG: JA` in the top-right toolbar toggles the live UI immediately (hidden in Release builds).
- **Command-line flag**: `VGMPlayer.exe --lang=en` (also `--lang en`, `/lang:en`, `--lang=ja`)
- **Environment variable**: `VGMPLAYER_LANG=en` (or `ja`)

### Getting Started, Requirements & License

#### Using Prebuilt Releases

1. Download `VGMPlayer-v*-win-x64.zip` from GitHub Releases (optionally verify its checksum using the accompanying `.sha256` file).
2. Extract the archive to any folder and launch `VGMPlayer.exe`.
3. Release binaries are currently unsigned (no Authenticode certificate), so **Windows Defender SmartScreen** may show a warning on first launch. Use the `.sha256` file to verify archive integrity.

#### Requirements

- Windows 10 22H2+ / 11 (x64)
- **[.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)** (**Desktop Runtime** is required; the base .NET Runtime alone is not sufficient)
- Microsoft Visual C++ 2015–2022 Redistributable (x64)

#### Data Storage & Uninstall

- Settings and the library database are stored at `%LocalAppData%\VGMPlayer\vgmplayer.db` (no registry entries are written). Schema upgrades automatically create a pre-migration backup in the same folder, and manual backup / folder shortcuts are available in Settings.
- Original VGM / VGZ files are never modified or copied.
- To uninstall, delete the extracted application folder and `%LocalAppData%\VGMPlayer`.

#### License

- See [CHANGELOG.md](CHANGELOG.md) for the release history.
- VGMPlayer is licensed under the **MIT License** ([LICENSE](LICENSE)).
- Third-party dependency licenses and notices (`libvgmplay`, `NAudio`, `Microsoft.Data.Sqlite`, `SkiaSharp`, `SQLitePCLRaw`) are documented in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
