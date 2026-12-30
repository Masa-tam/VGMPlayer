# libvgmplay ランタイム配置ディレクトリ (Windows x64)

[English](#english)

このリポジトリでは、バイナリ肥大化・配布境界の明確化のため `vgmplay.dll` および展開されるライセンス通知ファイルを Git 管理対象外としています。

## 対象バージョン

- バージョン・取得元 URL・SHA-256 は [../libvgmplay.lock.json](../libvgmplay.lock.json) で固定されています。
- 現行バージョン: `libvgmplay v1.2.0`（Player C ABI `1.6` / `1.0`〜`1.5` 後方互換維持）
- `libvgmplay-1.2.0-windows-x64.zip` SHA-256: `1c40c1b46c919e6d7b72c42c26530dc2c194b63e0ead79282c54120da91ca7d5`
- `vgmplay.dll` SHA-256: `da0b681282e95d3c05a137fff569946029ed7657661551ee64aacc84406ae852`

## 取得方法

リポジトリルートで以下を実行してください。

```powershell
# 公式 GitHub Releases から取得＋SHA-256 検証して配置（既存が一致する場合はスキップ）
powershell -ExecutionPolicy Bypass -File scripts/fetch-libvgmplay.ps1

# ローカルに展開済みの runtime ディレクトリから配置する場合（オフライン環境向け）
powershell -ExecutionPolicy Bypass -File scripts/fetch-libvgmplay.ps1 -LocalDir .\runtime
```

## 動作要件・ライセンス

- Windows 10 22H2+ / 11 x64 + Microsoft Visual C++ 2015–2022 再頒布可能パッケージ（x64、`VCRUNTIME140_1.dll` 含む）
- 配布時は `LICENSE` および `THIRD_PARTY_NOTICES.md` を保持してください（Release 公開・GitHub Actions では `THIRD_PARTY/libvgmplay/` へ自動同梱されます）。

---

## English

To keep the repository lightweight and maintain clean distribution boundaries, `vgmplay.dll` and its extracted license notice files are excluded from Git tracking.

### Pinned Version

- Version, download URL, and SHA-256 hashes are pinned in [../libvgmplay.lock.json](../libvgmplay.lock.json).
- Current version: `libvgmplay v1.2.0` (Player C ABI `1.6`, backward compatible with `1.0`–`1.5`)
- `libvgmplay-1.2.0-windows-x64.zip` SHA-256: `1c40c1b46c919e6d7b72c42c26530dc2c194b63e0ead79282c54120da91ca7d5`
- `vgmplay.dll` SHA-256: `da0b681282e95d3c05a137fff569946029ed7657661551ee64aacc84406ae852`

### How to Fetch

Run from the repository root:

```powershell
# Download from official GitHub Releases and verify SHA-256 (skips if already up to date)
powershell -ExecutionPolicy Bypass -File scripts/fetch-libvgmplay.ps1

# Or install from a locally extracted runtime directory (offline environments)
powershell -ExecutionPolicy Bypass -File scripts/fetch-libvgmplay.ps1 -LocalDir .\runtime
```

### Requirements & Licensing

- Windows 10 22H2+ / 11 x64 with Microsoft Visual C++ 2015–2022 Redistributable (x64, including `VCRUNTIME140_1.dll`)
- Retain `LICENSE` and `THIRD_PARTY_NOTICES.md` when redistributing (Release publishes and GitHub Actions bundle them automatically under `THIRD_PARTY/libvgmplay/`).
