# コボルーペ（CoboLoupe）

日立 COBOL（COBOL2002）のコピー句を読み込み、データファイルを項目どおりの表に展開して
**見る・絞り込む・Excel へコピー・編集・別ファイルへ書き出す** デスクトップツールです。Windows・Mac・Linux で動きます。

![コボルーペの画面](docs/images/screenshot.png)

## 特長

- **大きなファイルでもすぐ開く** — 全体をメモリに読み込まない（メモリマップ＋仮想グリッド）。10 GB・1 億件で開くまで約 0.1 秒
- **コピー句をそのまま使う** — REDEFINES・OCCURS・COPY 文・88 レベル・日本語のデータ名に対応。レコード種別が混在するファイルも種別ごとに表示。区分の値で REDEFINES の定義を切り替えることも可能
- **日本語の文字コード** — 日本語項目（PIC N）は EUC、英数字項目（PIC X）は ASCII と半角カナ（シフト JIS 1 バイト）。NEC 特殊文字・IBM 拡張文字も表示・編集可
- **数値** — ゾーン 10 進（日立の符号 3/7 と C/D/F）・パック 10 進・2 進（COMP / COMP-5）
- **絞り込み** — 項目と値で（＝・含む・範囲・空白・変換不能を含む など）。条件は「かつ／または」で組み合わせ。1 億件を数秒で走査
- **並べ替え** — 列見出しのクリックで昇順／降順。3 項目までの指定も可。並べた順でデータファイルに書き出せる（SORT の代わり）
- **2 つのファイルの比較** — 行の順番どおり、またはキー項目で突き合わせ、変更・追加・削除を色分けして一覧。違いを CSV に書き出し
- **Excel へコピー・書き出し** — 先頭の 0 や全角が崩れない形で貼り付け。表示中の列と行を Excel ブック（.xlsx）に書き出し（数値項目は先頭の 0 を表示した数値セル、100 万行超はシート分割）。CSV / TSV 書き出しも
- **コピー句の文字コード自動判定** — Shift-JIS／EUC／UTF-8 を判定（手動で選び直しも可）
- **編集と書き出し** — 元のファイルは上書きしない。直していない部分は元のバイトのまま、別のファイルへ書き出す
- **インストール不要** — 展開してすぐ使える（Windows は単一の exe、Mac は .app）。.NET のインストールも不要。ネットワークに接続しない

## ダウンロードと使い方

[Releases](https://github.com/lets2009/coboloupe/releases) から最新版をダウンロードして展開します。

| OS | ファイル | 起動 |
|---|---|---|
| Windows 10 / 11（64 ビット） | `CoboLoupe-v*-win-x64.zip` | `CoboLoupe.exe` |
| Mac（Apple シリコン） | `CoboLoupe-v*-osx-arm64.zip` | `CoboLoupe.app` |
| Mac（Intel） | `CoboLoupe-v*-osx-x64.zip` | `CoboLoupe.app` |
| Linux（x64） | `CoboLoupe-v*-linux-x64.tar.gz` | `CoboLoupe/CoboLoupe` |

署名のない配布物のため、初回起動時に Windows は「Windows によって PC が保護されました」（「詳細情報」→「実行」）、
Mac は「開けません」（「システム設定」→「プライバシーとセキュリティ」→「このまま開く」）と出ます。

使い方は同梱の [README.txt](README.txt) を参照してください。

**対応していないもの**：索引ファイル（ISAM）・相対ファイル、可変長レコード（行順ファイルは対応）、EBCDIC、浮動小数点（COMP-1 / COMP-2）。

## ライセンス

[Apache License 2.0](LICENSE)

---

以下は開発者向けです。

## 構成

| パス | 内容 |
|---|---|
| `src/CoboLoupe.Core` | 解析・文字コード・データ読み出し・編集・絞り込み・書き出し（netstandard2.0、UI 非依存） |
| `src/CoboLoupe.Desktop` | 画面（Avalonia 12、net10.0。Windows・Mac・Linux 共通） |
| `packaging/` | Mac の .app 用 Info.plist・アイコン、書庫づくり（pack.py） |
| `tests/CoboLoupe.Core.Tests` | xUnit |
| `tools/CoboLoupe.Tools` | 性能確認用（`gen` / `bench`） |
| `sample/` | 配布 zip に入れる見本 |

## 開発

.NET 10 SDK が必要。

```powershell
dotnet test
dotnet run --project src/CoboLoupe.Desktop -- sample/sample.dat sample/sample.cpy
```

画面の目視確認用に、起動引数で操作を自動実行できる（開発用）：

```powershell
CoboLoupe.exe <データ> <コピー句> [--mode text|hex|both] [--filter 項目 = 値] [--edit 行 項目 値]
              [--rule 項目 値 01名] [--layout コンボ番号] [--redefines グループ 解釈] [--goto 行]
              [--copy-to out.txt] [--xlsx out.xlsx] [--save out.dat] [--bench] [--screenshot shot.png]
```

## 配布物

```powershell
pwsh ./publish.ps1             # 4 種すべて（Mac・Linux 用の書庫に Python 3 を使う）
pwsh ./publish.ps1 osx-arm64   # 1 種だけ
```

`dist/` に win-x64 の zip、osx-arm64・osx-x64 の .app の zip、linux-x64 の tar.gz ができる（自己完結、.NET 不要）。版は `Directory.Build.props` の `Version`。署名・公証はしていないため、初回起動時に SmartScreen や Gatekeeper の確認が出る（README.txt に通し方を記載）。

## 性能（2026-12-18 計測）

`tools/CoboLoupe.Tools gen sample/sample.cpy big.dat 100000000`（100 バイト × 1 億件 = 10 GB、D: の SSD）→ `bench`、Release ビルド。

| 項目 | 目標 | 結果 |
|---|---|---|
| 開く（先頭 1 件の表示まで） | 1 秒以内 | 11 ms（画面ごとでは 103 ms） |
| 末尾 1 件の読み出し | 即時 | 0.04 ms |
| 絞り込み `D-KINGAKU > 50000`（一致 4,500 万件） | 300 MB/s 以上 | 5.3 秒・1,901 MB/s |
| 専用メモリ（最大） | 500 MB 未満 | 411 MB（大半は一致 4,500 万件分の行番号 360 MB） |

ワーキングセットはマップしたファイルのページキャッシュを含むため 10 GB 程度まで増えるが、共有・解放可能なページで、タスクマネージャーのメモリ欄（専用）には出ない。

### 画面（Avalonia 版、2026-12-19 計測）

23 バイト × 1 億件（2.3 GB）を開き、表を 300 回スクロールして 1 画面の描画時間を測った（`--bench`、Release）。

| 項目 | Windows 11 | Mac mini（Apple シリコン） |
|---|---|---|
| 開く | 145 ms | 31 ms |
| 1 画面の描画（中央値 / 95%） | 0.9 ms / 7.4 ms | 0.7 ms / 4.4 ms |
| メモリ（ワーキングセット） | 190 MB | 217 MB |
