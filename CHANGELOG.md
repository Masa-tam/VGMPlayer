# Changelog

[English](#english)

## 日本語

### [Unreleased]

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

### [Unreleased]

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
