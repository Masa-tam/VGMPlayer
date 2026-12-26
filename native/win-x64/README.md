# libvgmplay v1.1.0-rc.3 (Windows x64)

このディレクトリのバイナリおよびライセンス文書は、`ACoward-Kakuyomu/libvgmplay` のリリース候補 `v1.1.0-rc.3`（ローカル配置の `runtime/`）から取得したものです。

- `vgmplay.dll` SHA-256: `a7a97dd87bc8157b537d1fadbf76b29cdc95e4ce74098ec56ab93308fd273df4`
- Player C ABI: `1.4`（`1.0` / `1.1` / `1.2` / `1.3` 後方互換維持）
- 主な変更（v1.1.0-rc.2 → v1.1.0-rc.3）:
  - `open_with_opl4_rom` API 追加（ABI 1.4: YMF278B 波形 ROM 0x84 を含まない曲に利用者提供の 2 MiB ROM と任意 CRC32 を指定可能）
  - 互換モードにおける一部 OKIM6258 DAC ストリーム再生ノイズ修正（`mame.okim6258` `1.2.1`）
  - シーク後の観測状態復元、Voice / PCM / Peak 結果検査、不正クロック・終端欠落診断の改善
- ランタイム要件: Windows 10 22H2+ / 11 x64 + Microsoft Visual C++ 2015–2022 再頒布可能パッケージ（x64、`VCRUNTIME140_1.dll` 含む）
- 配布時は `LICENSE` および `THIRD_PARTY_NOTICES.md` を保持してください。
- 公式 v1.1.0-rc.3 のバイナリにはコード署名がありません。
