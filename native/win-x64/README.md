# libvgmplay v1.0.1 (Windows x64)

このディレクトリのバイナリおよびライセンス文書は、`ACoward-Kakuyomu/libvgmplay` の公式リリース `v1.0.1`（ローカル配置の `runtime/`）から取得したものです。

- `vgmplay.dll` SHA-256: `2135355937e33ca668aad980013a564846d230a87f629e62b687fcbb08c8a909`
- 主な変更（v1.0.0 → v1.0.1）:
  - 組込み Yamaha コアの SSG 音量バランス修正（YM2203 `ymfm.opn`: 25%、YM2608 `ymfm.opna`: 50%）
  - Player・Plugin ABI 1.0 の互換性は維持（API・ABI 変更なし）
  - 配布物に含まれないテスト専用依存の第三者通知を除外
- ランタイム要件: Windows 10 22H2+ / 11 x64 + Microsoft Visual C++ 2015–2022 再頒布可能パッケージ（x64、`VCRUNTIME140_1.dll` 含む）
- 配布時は `LICENSE` および `THIRD_PARTY_NOTICES.md` を保持してください。
- 公式 v1.0.1 のバイナリにはコード署名がありません。
