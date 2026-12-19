# 比較・並べ替え・「または」 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** コボルーペに 絞り込みの「または」・列の並べ替え・2 つのデータファイルの比較 を加え、v2.1.0 にする。

**Architecture:** ロジックはすべて `CoboLoupe.Core`（netstandard2.0、xUnit でテスト）に置き、`CoboLoupe.Desktop`（Avalonia）は表示と入力だけ。並べ替えの結果は既存の「表示中の行の一覧」`FilterResult` として持つので、表示・コピー・書き出しは手を入れずに並べた順で動く。比較は A（開いている `DataDocument`）と B（読み取り専用の `IRecordSource`）を端から突き合わせ、違いだけを追記型の結果に貯める。

**Tech Stack:** C# / .NET 10（Core は netstandard2.0）、Avalonia 12、xUnit。SDK は `/root/.dotnet`（`export PATH=/root/.dotnet:$PATH`）。

**Spec:** `docs/superpowers/specs/2026-12-19-compare-sort-or-design.md`

## Global Constraints

- 画面の文言・コメントは既存どおり日本語（です・ます調ではなく、既存の短い言い切り）。
- 元のデータファイルは決して書き換えない。B は読むだけ。
- 大きなファイルで UI を止めない：並べ替え・比較はバックグラウンド、`DataDocument.AcquireReader()` を取り、`doc.Closing` と自分の取り消しの両方で止まる（`FilterRunner.Start` と同じ作法）。
- 並べ替えの上限 2,000 万件（`RowSorter.MaxRows = 20_000_000`）。超えたら「先に絞り込んでください（n 件）」。
- 比較の違いの上限 1,000 万件（`DataComparer.MaxDiffs = 10_000_000`）。達したら「違いが多すぎるため 1,000 万件で止めました」。
- Core は netstandard2.0：`Int128`・`Span` を引数に取るラムダ・新しい BCL API は使えない（既存の `System.Memory` は可）。
- 既存の 289 テストを壊さない。テストは `dotnet test tests/CoboLoupe.Core.Tests`。

## Review Focus

- 数値キーの並べ替えで、負数・小数・空白・`#不正` が混ざる（負は値の小さい順、不正と空白は昇順の先頭）。→ Task 3 `Encode_Numeric_OrdersNegativesInvalidAndDecimals`
- 並べ替えた後に「行へ移動」「絞り込み結果を書き出す」を使う（移動は表示上の位置、書き出しは並べた順）。→ Task 4 `GoTo_WhenSorted_FindsViewPosition`、`Sorted_View_IsWhatExportsIterate`
- 比較の B が A より短い・長い、または最後に端数がある（余りは追加／削除、端数は無視）。→ Task 6 `ByOrder_LengthMismatch_AddsAndDeletes`
- キー比較で同じキーが片方に多い（出てきた順に 1 対 1、余りは追加／削除）。→ Task 6 `ByKey_DuplicateKeys_PairInOrder`
- 比較中に A を閉じる・中止する（例外を出さずに Cancelled で終わる）。→ Task 6 `Cancel_EndsAsCancelled`

---

### Task 1: 「または」の条件（Core）

**Files:**
- Modify: `src/CoboLoupe.Core/Filtering/FilterCondition.cs`
- Modify: `src/CoboLoupe.Core/Filtering/FilterPredicate.cs`
- Test: `tests/CoboLoupe.Core.Tests/Filtering/FilterTests.cs`

**Interfaces:**
- Produces: `public enum FilterConnector { And, Or }`; `public sealed record FilterCondition(ColumnDef Column, FilterOp Op, string Value, string? Value2 = null, FilterConnector Connector = FilterConnector.And)`（先頭の条件の Connector は無視）。

- [ ] **Step 1: 失敗するテストを書く**（`sample.dat` は 3 件：行 0 = K001/金額 12345、行 1 = K002/6789、行 2 = K003/17901）

```csharp
static FilterCondition Or(FilterCondition c) => c with { Connector = FilterConnector.Or };
[Fact] public void Or_EitherMatches() { using var d = Docs.Sample();
    Assert.Equal(new long[] { 0, 1 }, Run(d, C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K001"), Or(C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K002")))); }
[Fact] public void And_BindsTighterThanOr() { using var d = Docs.Sample();
    // (K001 かつ 金額<0) または K003 → 行 2 だけ
    Assert.Equal(new long[] { 2 }, Run(d, C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K001"), C(d, "D-KINGAKU", FilterOp.Less, "0"), Or(C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K003")))); }
[Fact] public void FirstConnector_IsIgnored() { using var d = Docs.Sample();
    Assert.Equal(new long[] { 1 }, Run(d, Or(C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K002")))); }
```

種別との組み合わせは `tests/CoboLoupe.Core.Tests/Layout/RedefinesRuleTests.cs` に足す（`ViewIndex_FiltersRowsOfThatView` と同じデータ・規則）:

```csharp
[Fact] public void ViewIndex_IsAndedWithOrGroups()
    // ViewIndex: 1（REC（DATA-B）＝行 1, 3）で、条件 KBN = "A" または B1 = "34" → 行 3 だけ（行 0・2 は KBN=A でも種別が違う）
```

- [ ] **Step 2: 失敗を確認** — `dotnet test tests/CoboLoupe.Core.Tests --filter FullyQualifiedName~FilterTests` → `FilterConnector` が無くてビルドエラー。
- [ ] **Step 3: 実装** — `TryCompile` で条件を Connector==Or の位置で区切ってグループ化（先頭は常にグループ開始）、各グループは今の AND 配列、述語は「種別の部分（AND）を満たし、かつ どれかのグループが全部真」。条件が 0 件なら種別の部分だけ。
- [ ] **Step 4: 全テスト通過を確認** — `dotnet test tests/CoboLoupe.Core.Tests` → Failed: 0。
- [ ] **Step 5: コミット** — `feat: 絞り込みに「または」を追加（Core）`

### Task 2: 「または」の画面

**Files:**
- Modify: `src/CoboLoupe.Desktop/Controls/FilterPanel.cs`
- Modify: `src/CoboLoupe.Desktop/Startup.cs`（開発用 `--filter-or 項目 演算子 値`：条件行を足して「または」にする）
- Modify: `src/CoboLoupe.Desktop/MainWindow.cs`（`DevFilterOr` を足すだけ）

**Interfaces:**
- Consumes: Task 1 の `FilterConnector`。

- [ ] **Step 1:** `Row` の先頭に `ComboBox Connector`（項目「かつ」「または」、幅 80、既定「かつ」）。パネルの最初の行では `IsVisible=false`、行を消して先頭が変わったら表示を更新。`GetConditions` は Connector を渡す（値が空で捨てた行の Connector は次の行に引き継がない＝そのまま捨てる）。
- [ ] **Step 2:** Xvfb で確認：`xvfb-run -a dotnet run --project src/CoboLoupe.Desktop -- sample/sample.dat sample/sample.cpy --filter D-KOKYAKU-CD = K001 --filter-or D-KOKYAKU-CD = K002 --screenshot /tmp/claude-0/s/188867293571/scratchpad/or.png` → 画像で 2 行が表示され、条件欄の 2 行目に「または」。
- [ ] **Step 3:** `dotnet build CoboLoupe.sln` 警告増なし。コミット `feat: 絞り込みの条件行に「かつ／または」`

### Task 3: 並べ替えキーの正規化と並べ替え本体（Core）

**Files:**
- Create: `src/CoboLoupe.Core/Sorting/SortKey.cs`（`SortKey` と `SortKeyEncoder`）
- Create: `src/CoboLoupe.Core/Sorting/RowSorter.cs`
- Test: `tests/CoboLoupe.Core.Tests/Sorting/SortTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record SortKey(ColumnDef Column, bool Descending = false);`
  - `public static class SortKeyEncoder { public static int Width(FieldDef f); public static int Width(IReadOnlyList<SortKey> keys); public static void Encode(IReadOnlyList<SortKey> keys, ReadOnlySpan<byte> record, Span<byte> dest); }`
  - `public static class RowSorter { public const long MaxRows = 20_000_000; public static string? CheckSize(long count, IReadOnlyList<SortKey> keys); public static Task<FilterResult> SortAsync(DataDocument doc, Func<long, long>? rowSelector, long count, IReadOnlyList<SortKey> keys, IProgress<double>? progress, CancellationToken ct); }`
  - `FilterResult.FromRows` は既存（`internal` のものは `public` のまま使う）。

キーの形（バイトを前から比べれば順序どおり）:
- 文字（英数字・日本語・集団）：項目のバイトそのまま `f.Length` バイト（レコードが短ければ英数字 0x20、日本語 `FullCodec.PadByte` で埋める）。
- 数値：`1 + D` バイト。`D = max(f.Digits, 格納桁)`、格納桁はゾーン `Length`、パック `2*Length-1`、2 進 `Length*3`。先頭 1 バイトは 不正・空白 0／負 1／0 以上 2、続いて `|Rescale(f.Scale).Unscaled|` を D 桁の ASCII 数字（左 0 埋め）、負なら各桁を `'9'-d+'0'`（9 の補数）。
- 降順はその項目ぶんのバイトを全部 `0xFF ^ b`。

- [ ] **Step 1: 失敗するテスト**

```csharp
// コピー句をテキストで作る（Docs.FromText）：
// 01 R. 05 K PIC X(3). 05 N PIC S9(3)V9 COMP-3. 05 Z PIC 9(3).
[Fact] public void Encode_Numeric_OrdersNegativesInvalidAndDecimals()
  // N の値 -12.5, -1.0, 空白, 0.0, 3.5, 不正(0xFF..) を書いたデータで、昇順に並べた N の表示が
  // ["", "#不正", "-012.5", "-001.0", "000.0", "003.5"] の不正・空白は先頭（その 2 つは元の行順）になる
[Fact] public void Text_SortsByBytes_ShortValuesFirst()   // "B", "AB", "A" → "A","AB","B"
[Fact] public void Descending_Reverses_AndIsStable()       // 同じ値の行は降順でも元の行順
[Fact] public void MultipleKeys_SecondBreaksTies()         // K 昇順、同じ K の中で Z 降順
[Fact] public void SortsOnlyTheGivenRows()                 // rowSelector で行 {2,0} を渡すと結果は 2 行だけ
[Fact] public void CheckSize_RejectsOverLimit()            // CheckSize(20_000_001, keys) == "先に絞り込んでください（20,000,001 件）"、20_000_000 は null
[Fact] public void Cancel_Throws_OperationCanceled()
```

- [ ] **Step 2:** 失敗を確認（`SortKey` 未定義）。
- [ ] **Step 3: 実装** — `SortAsync` は `doc.AcquireReader()` を取り `Task.Run`。キー幅 W で `byte[count*W]` に並列で詰め（`Parallel.For` でチャンク、各スレッドは `doc.ReadRow`）、`int[]` の添字を `Array.Sort` の比較（キーの `SequenceCompareTo`、同じなら添字）で並べ、`FilterResult.FromRows(添字→元の行番号, doc.RowCount)` を返す。`CheckSize` は件数超過のほか `count*W > int.MaxValue` も同じ文言で拒む。progress は詰める段階で 0〜0.5、並べ終わりで 1。
- [ ] **Step 4:** 全テスト通過。
- [ ] **Step 5:** コミット `feat: 並べ替え（Core）`

### Task 4: 並べ替えを ViewerSession に組み込む

**Files:**
- Modify: `src/CoboLoupe.Core/Session/ViewerSession.cs`
- Test: `tests/CoboLoupe.Core.Tests/Session/ViewerSessionTests.cs`

**Interfaces:**
- Consumes: Task 3。
- Produces（ViewerSession）:
  - `IReadOnlyList<SortKey> SortKeys`（空なら並べていない）、`bool Sorting`（実行中）
  - `string? Sort(IReadOnlyList<SortKey> keys)` — 開始。空なら `ClearSort()`。絞り込み実行中は `"絞り込みが終わってから並べ替えてください"`、件数超過は `RowSorter.CheckSize` の文言を返す。
  - `string? ToggleSort(int col)` — その列が先頭キーでなければ昇順 1 項目、昇順なら降順、降順なら解除。
  - `void ClearSort()` — 並べる前の表示（`_unsorted`：絞り込み結果または null）に戻す。
  - `void CancelSort()`
  - `long GoToTarget(long docRow)` は並べ替え中、表示の中でその行番号の位置を返し、無ければ `-1`。
- 規則：`RunFilter` / `FilterByValue` / `ClearView` / `ToggleEditedOnly` / `ChooseLayout` は並べ替えを解除（`SortKeys` を空に）。`Tick` で並べ替えの完了を取り込み `_view` を差し替え `SessionChange.RowCount|Data|Status` を返す。行の追加・削除で並べ替え中なら解除（既存の構造変更の扱いと同じ文言）。`StatusView` は並べ替え中 `"表示中: 並べ替え：D-KINGAKU ▼ ほか"`（2 項目以上で「ほか」、絞り込みもしていれば `"絞り込み結果・並べ替え：…"`）。`FilterStatus` に実行中 `"並べ替え中…"`、失敗はエラー文。

- [ ] **Step 1: 失敗するテスト**

```csharp
[Fact] public void ToggleSort_AscDescOff()            // D-KINGAKU：昇順 → 表示の行番号 [1,0,2]、もう一度 → [2,0,1]、もう一度 → View==null・SortKeys 空
[Fact] public void Sort_AppliesToFilterResult()        // D-KOKYAKU-CD ≠ K002 で絞り、D-KINGAKU 降順 → [2,0]
[Fact] public void Filter_ClearsSort()                 // 並べた後 RunFilter → SortKeys 空
[Fact] public void GoTo_WhenSorted_FindsViewPosition() // 降順で並べ、GoToTarget(元の行 1) == 表示位置、存在しない行は -1（絞り込み併用時）
[Fact] public void Sorted_View_IsWhatExportsIterate()  // RecordWriter.WriteAsync(doc, path, i => s.View!.GetRow(i), s.View.Count, …) の出力が並べた順のレコード
[Fact] public void Sort_WhileFiltering_IsRefused()
```
（完了待ちは `while (s.Sorting) { Thread.Sleep(5); s.Tick(); }` のヘルパーで。）

- [ ] **Step 2:** 失敗を確認。 **Step 3:** 実装。 **Step 4:** 全テスト通過。
- [ ] **Step 5:** コミット `feat: 並べ替えを表示に組み込む`

### Task 5: 並べ替えの画面

**Files:**
- Modify: `src/CoboLoupe.Desktop/Controls/VirtualGrid.cs`（`GridColumn.SortMark`（`""`/`"▲"`/`"▼"`）を見出しの右端に描く、`public event EventHandler<int>? ColumnHeaderClicked` を見出しの単クリック（境界のドラッグでない、ドラッグ選択でない）で発火）
- Create: `src/CoboLoupe.Desktop/Dialogs/SortDialog.cs`（3 段：項目コンボ＋「昇順／降順」、2・3 段目は「（なし）」可。OK で `List<SortKey>`）
- Modify: `src/CoboLoupe.Desktop/MainWindow.cs`（メニュー「表示」に「並べ替え…」「並べ替えを解除」、見出しクリックで `_s.ToggleSort(col)`、Tick の取り込み、中止ボタンは絞り込みと共用で `CancelSort` も呼ぶ、行へ移動で -1 なら「並べ替えた表示の中にその行はありません」）
- Modify: `src/CoboLoupe.Desktop/Startup.cs`（`--sort 項目[:desc]`、複数回で複数キー）

見出しクリックは今「列の選択」になっている（`VirtualGrid.cs` の 395 行付近）。列の選択は見出しのドラッグと Ctrl/Shift＋クリックに残し、修飾なしの単クリック（動かさずに離した）を並べ替えにする。

- [ ] **Step 1:** 実装。
- [ ] **Step 2:** Xvfb で `--sort D-KINGAKU:desc --screenshot …/sort.png`、画像で金額の降順・見出しに ▼・ステータスに「並べ替え：D-KINGAKU ▼」。
- [ ] **Step 3:** ビルド通過・コミット `feat: 列見出しのクリックと「並べ替え…」`

### Task 6: 比較（Core）

**Files:**
- Create: `src/CoboLoupe.Core/Compare/CompareResult.cs`
- Create: `src/CoboLoupe.Core/Compare/DataComparer.cs`
- Test: `tests/CoboLoupe.Core.Tests/Compare/CompareTests.cs`

**Interfaces:**
- Consumes: `SortKeyEncoder`（キーは常に昇順として使い、`Descending` は無視）。
- Produces:
  - `public enum DiffKind { Changed, Added, Deleted }`
  - `public readonly struct DiffEntry { public DiffKind Kind { get; } public long ARow { get; } public long BRow { get; } }`（無い側は -1）
  - `public sealed class CompareResult { long Count; DiffEntry Get(long i); long SameCount, ChangedCount, AddedCount, DeletedCount; long Scanned, Total; bool IsComplete, IsCancelled, StoppedAtLimit; string? Error; event EventHandler? Updated; bool Wait(TimeSpan); }`（`FilterResult` と同じブロック配列の追記型）
  - `public static class DataComparer { public const long MaxDiffs = 10_000_000; public static CompareResult Start(DataDocument a, IRecordSource b, IReadOnlyList<SortKey>? keys, CancellationToken ct); }` — keys が null か空なら行の順番どおり。
- 比べ方：A は `a.GetRecord` の長さ、B は `b.ReadRecord` の長さ。長さもバイトも同じなら「同じ」。
- 順番違反の `Error`：`"A の {n:N0} 行目でキーの順番が逆になっています。並べ替えて書き出したファイル同士で比べてください"`（B なら「B の」）。n は 1 始まり。違反時はそこで止め、それまでの結果は残す。
- 行順ファイル：開始時に `b` と `a.Source` の `IsCountFinal` を待つ（取り消し可能に）。

- [ ] **Step 1: 失敗するテスト**（データは一時ファイルに固定長で書く。コピー句 `01 R. 05 K PIC X(3). 05 V PIC X(5).`）

```csharp
[Fact] public void ByOrder_SameFiles_NoDiffs()                 // SameCount==3, Count==0
[Fact] public void ByOrder_ChangedRow()                        // 行 1 だけ違う → [Changed(1,1)]
[Fact] public void ByOrder_LengthMismatch_AddsAndDeletes()     // A 3 件, B 5 件＋端数 2 バイト → Added(-1,3), Added(-1,4)
[Fact] public void ByKey_InsertDeleteChange()                  // A: 001,002,004  B: 001(変更),003,004 → Changed(0,0), Deleted(1,-1), Added(-1,1), Same=1
[Fact] public void ByKey_DuplicateKeys_PairInOrder()           // A: 001,001  B: 001,001,001 → 先頭 2 組は比較、Added(-1,2)
[Fact] public void ByKey_OutOfOrder_StopsWithError()           // A: 002,001 → Error == "A の 2 行目でキーの順番が逆になっています。…"
[Fact] public void UsesUnsavedEditsOfA()                       // A の行を TrySetCell で B と同じにすると Same
[Fact] public void StopsAtLimit()                              // テスト用に internal の上限引数（Start のオーバーロード maxDiffs）を 2 にして StoppedAtLimit
[Fact] public void Cancel_EndsAsCancelled()
```

- [ ] **Step 2:** 失敗確認。 **Step 3:** 実装（`AcquireReader`、`Task.Run`、キーは 2 本の作業バッファで前の行のキーと比べて順番を確かめる）。 **Step 4:** 全テスト通過。
- [ ] **Step 5:** コミット `feat: 2 つのデータファイルの比較（Core）`

### Task 7: 比較結果の表示用モデルと CSV（Core）

**Files:**
- Create: `src/CoboLoupe.Core/Compare/CompareView.cs`
- Modify: `src/CoboLoupe.Core/Session/SessionTypes.cs`（`CellFlags` に `Diff = 4, Added = 8, Deleted = 16`）
- Test: `tests/CoboLoupe.Core.Tests/Compare/CompareViewTests.cs`

**Interfaces:**
- Consumes: Task 6、`ViewerSession.VisibleColumns`・`Mode`・`ViewerSession.Hex`。
- Produces: `public sealed class CompareView { public CompareView(CompareResult r, DataDocument a, IRecordSource b, IReadOnlyList<ColumnDef> cols, DisplayMode mode); long RowCount; string RowHeader(long i); CellView GetCell(long i, int col); string? GetTooltip(long i, int col); long? ARowOf(long i); string Summary { get; } void WriteCsv(TextWriter w); }`
  - `RowHeader`：`"変更 A12 / B12"`、`"追加 B15"`、`"削除 A20"`（1 始まり、桁区切りあり）。変更で表示列に違いが無ければ末尾に `"（表示外の項目が違う）"`。
  - `GetCell`：変更は B の値、A と項目のバイトが違えば `Diff`。追加は B の値＋`Added`、削除は A の値＋`Deleted`。表示モードの扱いは `ViewerSession.GetCell` と同じ。
  - `GetTooltip`：変更で違うセルは `"A: {A の表示}\nB: {B の表示}"`。
  - `Summary`：`"同じ {n:N0} 件・変更 {n:N0} 件・追加（B だけ）{n:N0} 件・削除（A だけ）{n:N0} 件"`、実行中は末尾に `"（比較中 {p}%）"`、上限停止・エラーは文言を続ける。
  - `WriteCsv`：見出し `種類,A 行番号,B 行番号,<列名…>`、変更のセルは違えば `"A の値 → B の値"`、同じならその値。CSV のクォートは既存 `CsvExporter` の規則に合わせる。

- [ ] **Step 1:** テスト `Headers_And_Flags`, `HiddenOnlyDiff_IsMarked`, `Tooltip_ShowsBoth`, `Csv_Format`（Task 6 のデータを流用）。 **Step 2:** 失敗確認。 **Step 3:** 実装。 **Step 4:** 通過。 **Step 5:** コミット `feat: 比較結果の表示モデルと CSV`

### Task 8: 比較の画面

**Files:**
- Create: `src/CoboLoupe.Desktop/Dialogs/CompareDialog.cs`（相手ファイル選択・形式・レコード長（A の値で初期化、相手を選んだら `RecordSourceFactory.Detect` の結果が A と違えば赤字で知らせる）・「行の順番どおり／キー項目で」・キー 3 段のコンボ）
- Create: `src/CoboLoupe.Desktop/CompareWindow.cs`（上に Summary と「中止」「違いを CSV に書き出す」、中央に `VirtualGrid`。背景色：Diff 薄い黄、Added 薄い緑、Deleted 薄い赤。300 ms のタイマーで行数と Summary を更新。行のダブルクリックで `ARowOf` があればメイン画面のその行へ移動。閉じたら取り消し・B を Dispose）
- Modify: `src/CoboLoupe.Desktop/Controls/VirtualGrid.cs`（`CellFlags` の新しい値で背景を塗る。既存の Error/Edited の塗りと同じ場所）
- Modify: `src/CoboLoupe.Desktop/MainWindow.cs`（「ファイル」に「別のファイルと比較…」、データ未オープンなら無効。A を閉じる・開き直すときは比較ウィンドウも閉じる）
- Modify: `src/CoboLoupe.Desktop/Startup.cs`（開発用 `--compare 相手 [キー,キー]` と `--compare-shot png`）

- [ ] **Step 1:** 実装。
- [ ] **Step 2:** Xvfb で確認：`sample.dat` の 1 件を書き換えたコピーと 1 件足したコピーを scratchpad に作り、`--compare` でキー `D-KOKYAKU-CD` と順番どおりの両方を撮影。画像で 変更セルが黄・追加行が緑・Summary の件数が正しい。
- [ ] **Step 3:** ビルド・全テスト通過、コミット `feat: 別のファイルと比較する画面`

### Task 9: 版と説明書

**Files:**
- Modify: `Directory.Build.props`（`<Version>2.1.0</Version>`）
- Modify: `README.txt`（「■ 絞り込み」に かつ／または の説明と例、新しい節「■ 並べ替え」「■ 別のファイルと比較」。上限・前提（キー比較は両方がキー順）・やらないことを書く）
- Modify: `README.md`（特長に 比較・並べ替え を 1 行ずつ、絞り込みの行に「かつ／または」）

- [ ] **Step 1:** 書く。 **Step 2:** `dotnet test` 全通過・`dotnet build CoboLoupe.sln` 成功。 **Step 3:** コミット `v2.1.0: 比較・並べ替え・「または」`
