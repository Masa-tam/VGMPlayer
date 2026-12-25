# libvgmplay v1.1.0-rc.1 (Windows x64)

このディレクトリのバイナリおよびライセンス文書は、`ACoward-Kakuyomu/libvgmplay` のリリース候補 `v1.1.0-rc.1`（ローカル配置の `runtime/`）から取得したものです。

- `vgmplay.dll` SHA-256: `67dae1022cb5f23898f3d497367519e4207988de0c45cb3d05cda378bae62e5f`
- Player C ABI: `1.2`（`1.0` / `1.1` 後方互換維持）
- 主な変更（v1.0.1 → v1.1.0-rc.1）:
  - `volume(index)` / `pitch(state, a4_hz)` API 追加（ABI 1.1）
  - `pcm(1, 0)` API 追加（ABI 1.2: C140 / MultiPCM の素材識別・自己相関音程推定・基準音程解決、RF5C68/164 の速度・位置・範囲コピー）
  - Voice 状態取得対応コアを 4 → 25 コアへ拡大（声別 Mute/Solo 制御は引き続き 4 コア）
  - 既定の互換モードで組込み YM2203 / YM2608 の SSG を主音量の 50% に調整（主音量 0 のみ YM2203=0.25 / YM2608=0.5、Strict はファイル指定値のまま）
- ランタイム要件: Windows 10 22H2+ / 11 x64 + Microsoft Visual C++ 2015–2022 再頒布可能パッケージ（x64、`VCRUNTIME140_1.dll` 含む）
- 配布時は `LICENSE` および `THIRD_PARTY_NOTICES.md` を保持してください。
- 公式 v1.1.0-rc.1 のバイナリにはコード署名がありません。
