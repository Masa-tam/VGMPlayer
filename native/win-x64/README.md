# libvgmplay v1.1.0-rc.2 (Windows x64)

このディレクトリのバイナリおよびライセンス文書は、`ACoward-Kakuyomu/libvgmplay` のリリース候補 `v1.1.0-rc.2`（ローカル配置の `runtime/`）から取得したものです。

- `vgmplay.dll` SHA-256: `779ff5bd6352c92622b7095c0d55f0e8fcd148fc565f5ac902eba2b44f1e2ec0`
- Player C ABI: `1.3`（`1.0` / `1.1` / `1.2` 後方互換維持）
- 主な変更（v1.1.0-rc.1 → v1.1.0-rc.2）:
  - `peaks(1, 0)` API（Voice Peak 1.0）追加（標準 51 コア中 49 コアで声別・出力バス別の実測最大振幅を取得可能。`tetorica.nes` / `tetorica.pwm` は対象外）
  - 再生修正（X1-010 の不正な声停止、YMZ280B の発音開始・終端、YM2608・Y8950 の ADPCM-B レジスタ転送、DAC ストリームの位置変更後ループ、シーク時の PCM 観測状態初期化）
  - 標準コアのうち 49 コアの `core_version` が `1.2.0` に更新
- ランタイム要件: Windows 10 22H2+ / 11 x64 + Microsoft Visual C++ 2015–2022 再頒布可能パッケージ（x64、`VCRUNTIME140_1.dll` 含む）
- 配布時は `LICENSE` および `THIRD_PARTY_NOTICES.md` を保持してください。
- 公式 v1.1.0-rc.2 のバイナリにはコード署名がありません。
