# VGMPlayer

`libvgmplay` v1.1.0-rc.1（`vgmplay.dll`, Player C API 1.2）を使用した Windows 10/11 x64 向け GUI VGM / VGZ プレイヤーです。

## 主な機能

- **VGM / VGZ ライブラリ管理**: 元パス参照（コピーなし）、D&D・ファイル/フォルダ再帰登録、ライブラリ更新（変更・欠損・復帰同期）、GD3 検索、全 48 チップ + variant（AND / OR）・デュアル構成フィルタ、警告/OPNA/未解析/リンク切れ絞り込み
- **プレイリスト管理**: 複数プレイリスト、重複登録可、D&D による登録＋追加および並び替え、`.m3u` / `.m3u8` インポート・エクスポート（UTF-8 / 相対パス優先）
- **音量管理（ラウドネス）**: ITU-R BS.1770-4 / EBU R128 準拠の自動事前解析・キャッシュ（曲単位 / プレイリスト単位切替可、全チップのコアバージョン込みで自動再解析・破損修復・途中終了後再開対応、目標既定 `-18.0 LUFS`、曲単位オーバーライド可、最大ブースト `+12.0 dB`）、`-1.0 dBTP` True Peak リミッター
- **15 バンドグラフィック EQ**: ISO 2/3 オクターブ（`25 Hz 〜 16 kHz`, `±12 dB`）、手動プリアンプ＋自動ヘッドルーム調整、複数プリセット保存・管理
- **表示 & チップ制御**: SkiaSharp による左右レベルメーター・FFT スペクトラムアナライザー・リアルタイム波形・LUFS 数値表示、チップ別オシロスコープ & ピークホールド/dB メーター、リアルタイム鍵盤表示、`BEFORE`/`AFTER` タップ切替、レジスタ/DAC アクティビティ LED、全 25 コアの Voice 音階・セント・PAN 状態表示（制御対応 4 コアは個別 M/S）、C140 / MultiPCM の PCM 音程推定・永続キャッシュ・手動補正（RF5C68/164 は速度・位置表示）、曲別ミキサーバランス保存 & 一括リセット
- **ループ・フェード・外部音色**: `AUTO`（VGM ヘッダー `0x7E`/`0x7F` 準拠）/ 回数指定 / 無期限ループ、ループ先頭へ戻って指定秒数フェードアウト、`compat` 既定 / `strict` 切替、OPNA リズム ROM・YM2413/VRC7 外部音色・標準コア選択
- **その他**: 単曲 WAV 出力（S16/F32、DSP 反映 ON/OFF、チップ別制御反映個別 ON/OFF、自前 RIFF WAV ライター）、WASAPI 出力デバイス・遅延・サンプルレート設定、ダーク/ライトテーマ、グローバルメディアキー、タスクトレイ常駐

## プロジェクト構成

- `src/VGMPlayer.Native`: `libvgmplay` C API 1.0 P/Invoke バインディング・安全ラッパー
- `src/VGMPlayer.Core`: 再生エンジン、リングバッファ、LUFS / EQ / リミッター / FFT、WAV 出力、M3U
- `src/VGMPlayer.Data`: SQLite データベース、ライブラリスキャナー、バックグラウンド LUFS 解析ワーカー
- `src/VGMPlayer.App`: WPF GUI（`VGMPlayer.exe`）
- `tests/VGMPlayer.Tests`: 単体・統合テスト
- `native/win-x64`: `libvgmplay` v1.1.0-rc.1 DLL・ライセンス通知

## ビルドと実行

```powershell
dotnet restore VGMPlayer.sln
dotnet build VGMPlayer.sln -c Debug
dotnet test tests/VGMPlayer.Tests/VGMPlayer.Tests.csproj -c Debug
dotnet publish src/VGMPlayer.App/VGMPlayer.App.csproj -c Release
```

Release 公開時は単一ファイル公開（フレームワーク依存 / `win-x64`）として構成されており、マネージド DLL は `VGMPlayer.exe` に統合され、ネイティブ DLL（`vgmplay.dll`・`libSkiaSharp.dll`・`e_sqlite3.dll`）とライセンス文書のみが `src/VGMPlayer.App/bin/Release/net10.0-windows/win-x64/publish/` に外部配置されます。

## 動作要件・ライセンス

- Windows 10/11 x64、.NET 10、Microsoft Visual C++ 2015–2022 再頒布可能パッケージ（x64）
- ライブラリおよび第三者ライセンス通知は `native/win-x64/LICENSE` および `native/win-x64/THIRD_PARTY_NOTICES.md` を参照してください。
