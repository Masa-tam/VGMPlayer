# VGMPlayer

`libvgmplay` v1.1.0（`vgmplay.dll`, Player C ABI 1.4）を使用した Windows 10/11 x64 向け GUI VGM / VGZ プレイヤーです。

## 主な機能

- **VGM / VGZ ライブラリ管理**: 元パス参照（コピーなし）、D&D・ファイル/フォルダ再帰登録、ライブラリ更新（変更・欠損・復帰同期）、GD3 検索、全 48 チップ + variant（AND / OR）・デュアル構成フィルタ、警告/OPNA/未解析/リンク切れ絞り込み
- **プレイリスト管理**: 複数プレイリスト、重複登録可、D&D による登録＋追加および並び替え、`.m3u` / `.m3u8` インポート・エクスポート（UTF-8 / 相対パス優先）
- **音量管理（ラウドネス）**: ITU-R BS.1770-4 / EBU R128 準拠の自動事前解析・キャッシュ（進捗バー・現在解析曲表示、手動再解析／ファイル追加の優先キュー、曲単位 / プレイリスト単位切替可、全チップのコアバージョン込みで自動再解析・破損修復・途中終了後再開対応、目標既定 `-18.0 LUFS`、曲単位オーバーライド可、最大ブースト `+12.0 dB`）、`-1.0 dBTP` True Peak リミッター
- **15 バンドグラフィック EQ**: ISO 2/3 オクターブ（`25 Hz 〜 16 kHz`, `±12 dB`）、手動プリアンプ＋自動ヘッドルーム調整、複数プリセット保存・管理
- **表示 & チップ制御**: SkiaSharp による左右ピークレベルメーター・FFT スペクトラムアナライザー・リアルタイム波形・LUFS 数値表示、チップ別オシロスコープ & ピークホールド/dB メーター、リアルタイム鍵盤表示、`BEFORE`/`AFTER` タップ切替、レジスタ/DAC アクティビティ LED、全 25 コアの Voice 音階・セント・PAN 状態表示（制御対応 4 コアは個別 M/S）、**Voice Peak（49/51 コア対応、Expander 展開時のみ有効化する軽量観測）**、C140 / MultiPCM の PCM 音程推定・永続キャッシュ・手動補正（RF5C68/164 は速度・位置表示）、曲別ミキサーバランス保存 & 一括リセット
- **ループ・フェード・外部音色 / ROM**: `AUTO`（VGM ヘッダー `0x7E`/`0x7F` 準拠）/ 回数指定 / 無期限ループ、ループ先頭へ戻って指定秒数フェードアウト、`compat` 既定 / `strict` 切替、OPNA リズム ROM（任意 CRC32 照合）・YMF278B (OPL4) 外部 2 MiB 波形 ROM（任意 CRC32 照合・曲内 `0x84` 自動優先）・YM2413/VRC7 外部音色・標準コア選択
- **その他**: 単曲 WAV 出力（S16/F32、DSP 反映 ON/OFF、チップ別制御反映個別 ON/OFF、自前 RIFF WAV ライター）、WASAPI 出力デバイス・遅延・サンプルレート設定、ダーク/ライトテーマ、グローバルメディアキー、タスクトレイ常駐

## プロジェクト構成

- `src/VGMPlayer.Native`: `libvgmplay` Player C ABI 1.4 P/Invoke バインディング・安全ラッパー（`volume` / `pitch` / `pcm` / `peaks` / `open_with_opl4_rom`）
- `src/VGMPlayer.Core`: 再生エンジン、リングバッファ、LUFS / EQ / リミッター / FFT、WAV 出力、M3U
- `src/VGMPlayer.Data`: SQLite データベース、ライブラリスキャナー、バックグラウンド LUFS 解析ワーカー
- `src/VGMPlayer.App`: WPF GUI（`VGMPlayer.exe`）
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
dotnet publish src/VGMPlayer.App/VGMPlayer.App.csproj -c Release -p:PublishProfile=win-x64 --no-restore
```

Release 公開時は単一ファイル公開（フレームワーク依存 / `win-x64`）として構成されており、マネージド DLL は `VGMPlayer.exe` に統合され、ネイティブ DLL（`vgmplay.dll`・`libSkiaSharp.dll`・`e_sqlite3.dll`）とライセンス文書（`THIRD_PARTY/libvgmplay/*`）のみが `src/VGMPlayer.App/bin/Release/net10.0-windows/win-x64/publish/` に外部配置されます。GitHub Releases（`v*` タグ）では GitHub Actions がこれらを自動同梱した ZIP と SHA-256 を生成します。

## 動作要件・ライセンス

- Windows 10 22H2+ / 11 x64、.NET 10、Microsoft Visual C++ 2015–2022 再頒布可能パッケージ（x64）
- VGMPlayer 本体は **MIT License**（[LICENSE](LICENSE)）で公開しています。
- 依存ライブラリ（`libvgmplay` / `NAudio` / `Microsoft.Data.Sqlite` / `SkiaSharp` / `SQLitePCLRaw`）のライセンスおよび第三者通知は [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) を参照してください。配布アーカイブには `LICENSE`・`THIRD_PARTY_NOTICES.md` および `THIRD_PARTY/libvgmplay/*`・`THIRD_PARTY/SkiaSharp/THIRD-PARTY-NOTICES.txt` が同梱されます。
