# Changelog

[English](#english)

## 日本語

### [1.1.0] - 2026-12-30

#### 追加

- `libvgmplay` v1.2.0（`vgmplay.dll`, Player C ABI 1.6）への更新と **6 つの新形式**対応（非圧縮 S98 V3・限定 V1、KSS、HES、NSF v1〔VRC6 / VRC7 / FDS / MMC5 / N163 / Sunsoft 5B 拡張〕、単体 SPC v0.30、PSF1 / MiniPSF〔依存 `.psflib` の相対パス自動読み込み対応〕）
- **複数曲（サブソング）対応**: 曲数既知の複数曲ファイル（NSF v1 / KSSX 等）の取り込み時自動展開と自然な曲順維持、再生中のサブソング切替、ライブラリへのサブソング展開、トラック一覧の形式列追加、拡張 M3U / M3U8（サブソング・演奏時間・フェード）のインポート／エクスポート
- **SPC / PSF1 声別観測・制御・ピーク表示**: S-DSP（8 声）・PlayStation SPU（24 声）の声別状態表示、個別 Mute/Solo、DRY ピーク表示（Expander 展開時のみ有効化）、およびオプションの PCM 音程推定（BRR / PSX ADPCM）対応
- **データベースのバックアップ機能**: スキーマ更新前の自動バックアップ作成と移行完了通知メッセージ、設定画面からの手動バックアップ作成・データフォルダを開くボタンを追加

#### 変更

- **PCM 音程推定・手動補正のオプトイン化（既定 OFF）**: C140 / MultiPCM / SPC / PSF1 の PCM 音程推定・手動補正を設定画面で有効化する実験的機能へ変更（OFF 時は PCM 識別・解析を実行せず、補正ボタンも非表示）
- **データベーススキーマ v5 への更新と書き込み負荷低減**: 複数曲対応（v4）と自動推定 PCM キャッシュの一回限りの整理（v5、手動補正は保持）を実施。SQLite の `PRAGMA synchronous = NORMAL` 設定とトラック登録・PCM キャッシュ保存のバッチ化により SSD 書き込み頻度を大幅に削減
- **移行時の注意**: `v1.0.0`（DB v3）からアップグレードすると、初回起動時に自動バックアップを作成してから v5 へ移行します。移行後の DB は旧版（`v1.0.0`）では開けません（より新しいスキーマ版を検出した際の起動保護ガードも追加）

#### 修正

- ビジュアライザー・Voice 音階/鍵盤・Voice ピーク・レジスタ/DAC LED の表示を、WASAPI 出力遅延およびリミッター先読みを考慮した実際の発音位置に同期
- 声別制御・イベント観測・外部バンク照会が非対応の形式／トラックでの再生時エラーを解消

### [1.0.0] - 2026-12-27

#### 追加

- `libvgmplay` v1.1.0（`vgmplay.dll`, Player C ABI 1.4）採用の Windows 10/11 x64 向け初回公開リリース
- **多言語 UI（日本語 / 英語）**: OS の表示言語（`CurrentUICulture`）から起動時に自動判定し、設定画面から「自動 / 日本語 / English」の手動切替に対応（Debug ビルド専用の英語表示切替ツールバーボタン / `--lang` / `VGMPLAYER_LANG` も搭載）
- **VGM / VGZ ライブラリ & プレイリスト管理**: 元パス参照（コピーなし）、D&D・フォルダ再帰登録、ライブラリ更新（変更・欠損・復帰同期）、GD3 検索、全 48 チップ + variant（AND / OR）・デュアル構成フィルタ、複数プレイリスト、`.m3u` / `.m3u8` インポート・エクスポート
- **音量管理（ラウドネス）**: ITU-R BS.1770-4 / EBU R128 準拠の自動事前解析・キャッシュ（進捗バー・現在解析曲表示、優先キュー、曲単位 / プレイリスト単位切替、チップ別コアバージョン連動の再解析・破損修復・途中再開対応、目標既定 `-18.0 LUFS`、曲別オーバーライド、最大ブースト `+12.0 dB`）、`-1.0 dBTP` True Peak リミッター
- **15 バンドグラフィック EQ**: ISO 2/3 オクターブ（`25 Hz 〜 16 kHz`, `±12 dB`）、手動プリアンプ・自動ヘッドルーム調整、プリセット保存・管理
- **ビジュアライザー & チップ制御**: SkiaSharp によるステレオピークレベルメーター・FFT スペクトラムアナライザー・リアルタイム波形・LUFS 数値表示、チップ別オシロスコープ & ピーク/dB メーター、リアルタイム鍵盤表示、`BEFORE`/`AFTER` タップ切替、レジスタ/DAC LED、全 25 コアの Voice 音階・セント・PAN 表示（制御対応 4 コアは個別 M/S）、Voice Peak 表示（49/51 コア対応、Expander 展開時のみ有効化）、C140 / MultiPCM の PCM 音程推定・永続キャッシュ・手動補正（RF5C68/164 は速度・位置表示）、曲別ミキサーバランス保存・リセット
- **ループ・フェード・外部音色 / ROM**: `AUTO`（VGM ヘッダー `0x7E`/`0x7F` 準拠）/ 回数指定 / 無期限ループ、ループ先頭戻しフェードアウト、`compat` / `strict` 解析モード切替、OPNA リズム ROM（任意 CRC32 照合）、YMF278B (OPL4) 外部 2 MiB 波形 ROM（任意 CRC32 照合・内蔵 `0x84` 自動優先）、YM2413 / VRC7 外部音色、標準コア選択
- **その他**: 単曲 WAV 出力（S16/F32、DSP / チップ別制御反映 ON/OFF）、WASAPI 出力デバイス・遅延・サンプルレート設定、ダーク/ライトテーマ、グローバルメディアキー、タスクトレイ常駐、設定画面のバージョン表示
- **配布・ライセンス整備**: `VGMPlayer.exe`（フレームワーク依存単一ファイル / `win-x64`）+ ネイティブ DLL + 各種ライセンス / 第三者通知（MIT License、`THIRD_PARTY_NOTICES.md`、`libvgmplay` / `SkiaSharp` 通知）の自動同梱、GitHub Actions によるタグ連動バージョン付与・ZIP / `.sha256` 自動生成

---

## English

### [1.1.0] - 2026-12-30

#### Added

- Upgraded to `libvgmplay` v1.2.0 (`vgmplay.dll`, Player C ABI 1.6) with **6 newly supported formats**: uncompressed S98 (V3 & limited V1), KSS, HES, NSF v1 (VRC6 / VRC7 / FDS / MMC5 / N163 / Sunsoft 5B expansions), standalone SPC v0.30, and PSF1 / MiniPSF (automatic relative `.psflib` resource loading).
- **Multi-song (Subsong) Support**: Automatic subsong expansion on import for containers with known song counts (e.g., NSF v1 / KSSX) while preserving natural track order, live subsong switching during playback, manual library expansion, a Format column in the track list, and extended M3U / M3U8 import/export (subsong, duration, and fade metadata).
- **SPC / PSF1 Voice Observation, Control & Peaks**: Per-voice state readout, Mute/Solo, DRY peak metering (lazily enabled only while the expander is open), and optional PCM pitch estimation (BRR / PSX ADPCM) for S-DSP (8 voices) and PlayStation SPU (24 voices).
- **Database Backup Support**: Automatic pre-migration backup with a startup migration notice, plus manual database backup and Open Data Folder buttons in Settings.

#### Changed

- **PCM Pitch Estimation & Manual Override Opt-In (default OFF)**: Made C140 / MultiPCM / SPC / PSF1 PCM pitch estimation and manual override an opt-in experimental setting (when OFF, PCM identification/analysis is skipped and the Tune button is hidden).
- **Database Schema v5 & Reduced SSD Writes**: Added multi-song schema support (v4) and a one-time cleanup of auto-estimated PCM cache rows (v5, preserving manual overrides). Enabled `PRAGMA synchronous = NORMAL` and batched track upserts and PCM cache saves to significantly reduce SSD write frequency.
- **Migration Note**: Upgrading from `v1.0.0` (DB v3) automatically creates a backup on first launch before migrating to schema v5. The migrated database cannot be opened by `v1.0.0` (a guard now rejects newer schema versions on startup).

#### Fixed

- Synchronized visualizers, Voice notes/keyboard, Voice peaks, and register/DAC LEDs to the audible playback position accounting for WASAPI output delay and limiter lookahead.
- Fixed playback errors on formats/tracks that do not support voice control, event observation, or external bank queries.

### [1.0.0] - 2026-12-27

#### Added

- Initial public release for Windows 10/11 x64 powered by `libvgmplay` v1.1.0 (`vgmplay.dll`, Player C ABI 1.4).
- **Bilingual UI (Japanese / English)**: Automatic OS UI culture (`CurrentUICulture`) detection at startup with an `Auto / 日本語 / English` selector in Settings (plus Debug-build-only `DBG: EN/JA` button, `--lang`, and `VGMPLAYER_LANG` overrides).
- **VGM / VGZ Library & Playlist Management**: In-place path references (no file copying), drag & drop and recursive folder import, library refresh (change/missing/recovery sync), GD3 search, 48-chip + variant filtering (AND / OR) and dual-chip filter, multiple playlists, and `.m3u` / `.m3u8` import/export.
- **Loudness Normalization**: Automatic background ITU-R BS.1770-4 / EBU R128 analysis and caching (progress bar and current track readout, priority queue, Track / Playlist scope toggle, sound core version invalidation, corrupt cache repair and shutdown resume, default `-18.0 LUFS` target with per-track override, `+12.0 dB` max boost), plus `-1.0 dBTP` True Peak limiter.
- **15-Band Graphic EQ**: ISO 2/3-octave (`25 Hz – 16 kHz`, `±12 dB`), manual preamp with automatic headroom compensation, and preset management.
- **Visualizers & Chip Control**: SkiaSharp stereo peak meter, FFT spectrum analyzer, real-time waveform, LUFS readout, per-chip oscilloscope and peak/dB meter, real-time piano keyboard, `BEFORE`/`AFTER` tap toggle, register/DAC LEDs, 25-core Voice note/cents/PAN monitor (4 cores with per-voice Mute/Solo), lazy Voice Peak metering (49/51 cores, enabled only while the expander is open), C140 / MultiPCM sample pitch estimation with persistent cache and manual override (RF5C68/164 rate/position readout), and per-track saved chip balance and reset.
- **Loops, Fade & External Banks / ROM**: `AUTO` (VGM header `0x7E`/`0x7F`) / fixed repeat / unbounded loops, loop-wrap fade-out, `compat` / `strict` parse mode, OPNA rhythm ROM (optional CRC32 check), YMF278B (OPL4) external 2 MiB wave ROM (optional CRC32 check; embedded `0x84` ROMs automatically preserved), YM2413 / VRC7 external banks, and standard core selection.
- **Utilities**: Single-track WAV export (S16/F32, optional DSP and per-chip controls), WASAPI device/latency/sample-rate settings, dark/light themes, global media keys, system tray support, and version info readout in Settings.
- **Packaging & Licensing**: Framework-dependent single-file `VGMPlayer.exe` (`win-x64`) bundled with native DLLs, MIT `LICENSE`, `THIRD_PARTY_NOTICES.md`, and `libvgmplay` / `SkiaSharp` notices, plus tag-driven versioning and `.sha256` archive generation via GitHub Actions.
