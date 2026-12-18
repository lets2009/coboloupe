using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Copybook
{
    /// <summary>日立 COBOL のコピー句（データ記述）を解析する。</summary>
    public static class CopybookParser
    {
        private const int MaxCopyDepth = 10;

        private sealed class Token
        {
            public string Text;
            public int Line;
            public string Source;
            public Token(string text, int line, string source) { Text = text; Line = line; Source = source; }
            public string Up => Text.ToUpperInvariant();
            public bool IsPeriod => Text == ".";
            public override string ToString() => Text;
        }

        private static readonly HashSet<string> ClauseKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PIC", "PICTURE", "USAGE", "OCCURS", "REDEFINES", "SIGN", "LEADING", "TRAILING", "VALUE", "VALUES",
            "JUSTIFIED", "JUST", "BLANK", "SYNC", "SYNCHRONIZED", "GLOBAL", "EXTERNAL", "RENAMES", "IS",
            "COMP", "COMP-1", "COMP-2", "COMP-3", "COMP-4", "COMP-5", "COMPUTATIONAL", "COMPUTATIONAL-1",
            "COMPUTATIONAL-2", "COMPUTATIONAL-3", "COMPUTATIONAL-4", "COMPUTATIONAL-5", "BINARY", "PACKED-DECIMAL",
            "DISPLAY", "DISPLAY-1", "NATIONAL", "INDEX", "POINTER",
        };

        // ---------------- 公開 API ----------------

        public static CopybookDocument ParseFile(string path)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
            var text = ReadSource(path);
            return Parse(text, Path.GetFileName(path), name => ResolveInFolder(dir, name));
        }

        public static CopybookDocument Parse(string text, string sourceName, Func<string, string?> resolveCopy)
        {
            var tokens = Tokenize(text, sourceName);
            tokens = ExpandCopies(tokens, resolveCopy, 0);
            return BuildDocument(tokens, sourceName);
        }

        /// <summary>UTF-8（BOM あり、または厳密に UTF-8 として読める）でなければ Shift-JIS として読む。</summary>
        public static string ReadSource(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(932).GetString(bytes);
            }
        }

        private static string? ResolveInFolder(string dir, string name)
        {
            foreach (var cand in new[] { name, name + ".cpy", name + ".cbl", name + ".CPY", name + ".CBL", name + ".cob", name + ".COB" })
            {
                var p = Path.Combine(dir, cand);
                if (File.Exists(p)) return ReadSource(p);
            }
            return null;
        }

        // ---------------- 行の前処理と字句解析 ----------------

        private static int Width(char c) => c < 0x80 || (c >= 0xFF61 && c <= 0xFF9F) ? 1 : 2;

        /// <summary>桁（1 始まり、日本語は 2 桁）で from..to を取り出す。</summary>
        private static string SliceCols(string line, int from, int to)
        {
            var sb = new StringBuilder();
            int col = 1;
            foreach (var c in line)
            {
                int w = Width(c);
                if (col >= from && col + w - 1 <= to) sb.Append(c);
                col += w;
                if (col > to) break;
            }
            return sb.ToString();
        }

        private static bool LooksFixed(string line)
        {
            if (line.Length < 7) return false;
            for (int i = 0; i < 6; i++) if (!(char.IsDigit(line[i]) || line[i] == ' ')) return false;
            return " *-/Dd".IndexOf(line[6]) >= 0;
        }

        private static List<Token> Tokenize(string text, string source)
        {
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var nonBlank = lines.Where(l => l.Trim().Length > 0).ToList();
            bool isFixed = nonBlank.Count > 0 && nonBlank.Count(LooksFixed) * 2 >= nonBlank.Count;
            var tokens = new List<Token>();
            for (int li = 0; li < lines.Length; li++)
            {
                var raw = lines[li].Replace('\t', ' ');
                string body;
                if (isFixed)
                {
                    if (raw.Length >= 7 && "*/Dd".IndexOf(raw[6]) >= 0) continue;
                    body = SliceCols(raw, 8, 72);
                }
                else
                {
                    var t = raw.TrimStart();
                    if (t.StartsWith("*")) continue;
                    body = raw;
                }
                int cmt = IndexOfInlineComment(body);
                if (cmt >= 0) body = body.Substring(0, cmt);
                TokenizeLine(body, li + 1, source, tokens);
            }
            return tokens;
        }

        private static int IndexOfInlineComment(string s)
        {
            char q = '\0';
            for (int i = 0; i < s.Length - 1; i++)
            {
                if (q != '\0') { if (s[i] == q) q = '\0'; continue; }
                if (s[i] == '\'' || s[i] == '"') { q = s[i]; continue; }
                if (s[i] == '*' && s[i + 1] == '>') return i;
            }
            return -1;
        }

        private static bool IsSep(char c) => c == ' ' || c == '　';

        private static void TokenizeLine(string s, int line, string source, List<Token> tokens)
        {
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (IsSep(c)) { i++; continue; }
                if ((c == ',' || c == ';') && (i + 1 >= s.Length || IsSep(s[i + 1]))) { i++; continue; }
                if (c == '.' && (i + 1 >= s.Length || IsSep(s[i + 1]))) { tokens.Add(new Token(".", line, source)); i++; continue; }
                if (c == '\'' || c == '"')
                {
                    int j = s.IndexOf(c, i + 1);
                    while (j >= 0 && j + 1 < s.Length && s[j + 1] == c) j = s.IndexOf(c, j + 2); // '' のエスケープ
                    if (j < 0) j = s.Length - 1;
                    tokens.Add(new Token(s.Substring(i, j - i + 1), line, source));
                    i = j + 1;
                    continue;
                }
                if (c == '=' && i + 1 < s.Length && s[i + 1] == '=')
                {
                    int j = s.IndexOf("==", i + 2, StringComparison.Ordinal);
                    if (j < 0) j = s.Length - 2;
                    tokens.Add(new Token(s.Substring(i, j - i + 2), line, source));
                    i = j + 2;
                    continue;
                }
                int k = i;
                while (k < s.Length && !IsSep(s[k]))
                {
                    if (s[k] == '.' && (k + 1 >= s.Length || IsSep(s[k + 1]))) break;
                    if ((s[k] == ',' || s[k] == ';') && (k + 1 >= s.Length || IsSep(s[k + 1]))) break;
                    k++;
                }
                tokens.Add(new Token(s.Substring(i, k - i), line, source));
                i = k;
            }
        }

        // ---------------- COPY 文の展開 ----------------

        private static List<Token> ExpandCopies(List<Token> tokens, Func<string, string?> resolve, int depth)
        {
            var result = new List<Token>();
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (!t.Up.Equals("COPY")) { result.Add(t); continue; }
                if (depth >= MaxCopyDepth) throw new CopybookException(t.Source, t.Line, "COPY 文の入れ子が深すぎます");
                if (i + 1 >= tokens.Count) throw new CopybookException(t.Source, t.Line, "COPY 文に名前がありません");
                var name = Unquote(tokens[i + 1].Text);
                int j = i + 2;
                if (j + 1 < tokens.Count && (tokens[j].Up == "OF" || tokens[j].Up == "IN")) j += 2;
                var replacing = new List<(string From, string To, bool Pseudo)>();
                if (j < tokens.Count && tokens[j].Up == "REPLACING")
                {
                    j++;
                    while (j + 2 < tokens.Count && !tokens[j].IsPeriod)
                    {
                        if (tokens[j + 1].Up != "BY") throw new CopybookException(t.Source, tokens[j].Line, "COPY REPLACING を解釈できません");
                        bool pseudo = tokens[j].Text.StartsWith("==");
                        replacing.Add((StripPseudo(tokens[j].Text), StripPseudo(tokens[j + 2].Text), pseudo));
                        j += 3;
                    }
                }
                if (j < tokens.Count && tokens[j].IsPeriod) j++;
                var text = resolve(name);
                if (text == null) throw new CopybookException(t.Source, t.Line, $"COPY 文のファイルが見つかりません: {name}（同じフォルダに置いてください）");
                var inner = Tokenize(text, name);
                foreach (var it in inner)
                {
                    foreach (var r in replacing)
                    {
                        if (r.Pseudo) it.Text = it.Text.Replace(r.From, r.To);
                        else if (string.Equals(it.Text, r.From, StringComparison.OrdinalIgnoreCase)) it.Text = r.To;
                    }
                }
                result.AddRange(ExpandCopies(inner, resolve, depth + 1));
                i = j - 1;
            }
            return result;
        }

        private static string Unquote(string s) =>
            s.Length >= 2 && (s[0] == '\'' || s[0] == '"') && s[s.Length - 1] == s[0] ? s.Substring(1, s.Length - 2) : s;

        private static string StripPseudo(string s) =>
            s.StartsWith("==") && s.EndsWith("==") && s.Length >= 4 ? s.Substring(2, s.Length - 4).Trim() : s;

        // ---------------- 文の解析 ----------------

        private static CopybookDocument BuildDocument(List<Token> tokens, string sourceName)
        {
            var records = new List<DataItem>();
            var stack = new List<DataItem>();
            DataItem? lastNon88 = null;
            int pos = 0;
            while (pos < tokens.Count)
            {
                var stmt = new List<Token>();
                while (pos < tokens.Count && !tokens[pos].IsPeriod) stmt.Add(tokens[pos++]);
                pos++; // ピリオド
                if (stmt.Count == 0) continue;
                var first = stmt[0];
                if (!int.TryParse(first.Text, out var level))
                    throw new CopybookException(first.Source, first.Line, $"レベル番号がありません: {first.Text}");
                if (level == 66) continue;
                if (level == 88)
                {
                    if (lastNon88 == null) throw new CopybookException(first.Source, first.Line, "88 レベルの親項目がありません");
                    lastNon88.Conditions.Add(Parse88(stmt));
                    continue;
                }
                if (!(level >= 1 && level <= 49) && level != 77)
                    throw new CopybookException(first.Source, first.Line, $"レベル番号が不正です: {first.Text}");
                var item = ParseEntry(stmt, level);
                lastNon88 = item;
                if (level == 1 || level == 77)
                {
                    records.Add(item);
                    stack.Clear();
                    stack.Add(item);
                    continue;
                }
                while (stack.Count > 0 && stack[stack.Count - 1].Level >= level) stack.RemoveAt(stack.Count - 1);
                if (stack.Count == 0) throw new CopybookException(first.Source, first.Line, "01 レベルの前に項目があります");
                var parent = stack[stack.Count - 1];
                if (parent.Picture != null) throw new CopybookException(first.Source, first.Line, $"PIC のある項目 {parent.Name} の下に項目があります");
                parent.Children.Add(item);
                stack.Add(item);
            }
            if (records.Count == 0) throw new CopybookException(sourceName, 0, "レコード定義（01 レベル）が見つかりません");
            foreach (var r in records) Finish(r, null);
            return new CopybookDocument(records);
        }

        private static ConditionName Parse88(List<Token> stmt)
        {
            var name = stmt.Count > 1 ? stmt[1].Text : "";
            int i = 2;
            if (i < stmt.Count && (stmt[i].Up == "VALUE" || stmt[i].Up == "VALUES")) i++;
            if (i < stmt.Count && (stmt[i].Up == "IS" || stmt[i].Up == "ARE")) i++;
            return new ConditionName(name, string.Join(" ", stmt.Skip(i).Select(t => t.Text)));
        }

        private static DataItem ParseEntry(List<Token> stmt, int level)
        {
            var item = new DataItem { Level = level, Line = stmt[0].Line, SourceName = stmt[0].Source };
            int i = 1;
            if (i < stmt.Count && !ClauseKeywords.Contains(stmt[i].Text))
            {
                item.Name = stmt[i].Up == "FILLER" ? "FILLER" : stmt[i].Text;
                i++;
            }
            Exception Err(string msg) => new CopybookException(stmt[0].Source, stmt[Math.Min(i, stmt.Count - 1)].Line, msg);
            bool Is(int k, string w) => k < stmt.Count && stmt[k].Up == w;

            while (i < stmt.Count)
            {
                var w = stmt[i].Up;
                switch (w)
                {
                    case "PIC":
                    case "PICTURE":
                        i++;
                        if (Is(i, "IS")) i++;
                        if (i >= stmt.Count) throw Err("PIC 句に内容がありません");
                        item.Picture = stmt[i].Text.ToUpperInvariant();
                        try { item.Pic = PictureInfo.Parse(item.Picture); }
                        catch (FormatException ex) { throw Err(ex.Message); }
                        i++;
                        break;
                    case "USAGE":
                        i++;
                        if (Is(i, "IS")) i++;
                        if (i >= stmt.Count) throw Err("USAGE 句に内容がありません");
                        SetUsage(item, stmt[i].Up, Err);
                        i++;
                        break;
                    case "OCCURS":
                    {
                        i++;
                        if (i >= stmt.Count || !int.TryParse(stmt[i].Text, out var n)) throw Err("OCCURS の回数を解釈できません");
                        i++;
                        if (Is(i, "TO"))
                        {
                            i++;
                            if (i >= stmt.Count || !int.TryParse(stmt[i].Text, out n)) throw Err("OCCURS の回数を解釈できません");
                            i++;
                        }
                        if (n <= 0) throw Err("OCCURS の回数が 0 以下です");
                        item.Occurs = n;
                        if (Is(i, "TIMES")) i++;
                        while (i < stmt.Count)
                        {
                            if (Is(i, "DEPENDING"))
                            {
                                i++;
                                if (Is(i, "ON")) i++;
                                if (i < stmt.Count) item.DependingOn = stmt[i++].Text;
                            }
                            else if (Is(i, "ASCENDING") || Is(i, "DESCENDING") || Is(i, "INDEXED"))
                            {
                                i++;
                                while (i < stmt.Count && (stmt[i].Up == "KEY" || stmt[i].Up == "IS" || stmt[i].Up == "BY" || !ClauseKeywords.Contains(stmt[i].Text))
                                       && stmt[i].Up != "DEPENDING" && stmt[i].Up != "ASCENDING" && stmt[i].Up != "DESCENDING" && stmt[i].Up != "INDEXED")
                                    i++;
                            }
                            else break;
                        }
                        break;
                    }
                    case "REDEFINES":
                        i++;
                        if (i >= stmt.Count) throw Err("REDEFINES の対象がありません");
                        item.Redefines = stmt[i++].Text;
                        break;
                    case "SIGN":
                    case "LEADING":
                    case "TRAILING":
                    {
                        if (w == "SIGN") { i++; if (Is(i, "IS")) i++; }
                        bool leading = Is(i, "LEADING");
                        if (!leading && !Is(i, "TRAILING")) throw Err("SIGN 句を解釈できません");
                        i++;
                        bool separate = false;
                        if (Is(i, "SEPARATE")) { separate = true; i++; if (Is(i, "CHARACTER")) i++; }
                        item.SignClause = leading
                            ? (separate ? SignPosition.LeadingSeparate : SignPosition.LeadingOverpunch)
                            : (separate ? SignPosition.TrailingSeparate : SignPosition.TrailingOverpunch);
                        break;
                    }
                    case "VALUE":
                    case "VALUES":
                        i++;
                        while (i < stmt.Count && !IsClauseStart(stmt[i].Up)) i++;
                        break;
                    case "JUSTIFIED":
                    case "JUST":
                        i++; if (Is(i, "RIGHT")) i++; break;
                    case "BLANK":
                        i++; if (Is(i, "WHEN")) i++; if (i < stmt.Count) i++; break;
                    case "SYNC":
                    case "SYNCHRONIZED":
                        i++; if (Is(i, "LEFT") || Is(i, "RIGHT")) i++; break;
                    case "GLOBAL":
                    case "EXTERNAL":
                    case "IS":
                        i++; break;
                    default:
                        if (IsUsageWord(w)) { SetUsage(item, w, Err); i++; break; }
                        throw Err($"解釈できない語があります: {stmt[i].Text}");
                }
            }
            return item;
        }

        private static bool IsClauseStart(string up) =>
            up == "PIC" || up == "PICTURE" || up == "USAGE" || up == "OCCURS" || up == "REDEFINES" || up == "SIGN"
            || up == "JUSTIFIED" || up == "JUST" || up == "BLANK" || up == "SYNC" || up == "SYNCHRONIZED" || IsUsageWord(up);

        private static bool IsUsageWord(string up) =>
            up.StartsWith("COMP") || up == "BINARY" || up == "PACKED-DECIMAL" || up == "DISPLAY" || up == "DISPLAY-1"
            || up == "NATIONAL" || up == "INDEX" || up == "POINTER";

        private static void SetUsage(DataItem item, string up, Func<string, Exception> err)
        {
            switch (up)
            {
                case "DISPLAY": item.Usage = UsageKind.Display; break;
                case "NATIONAL": case "DISPLAY-1": item.Usage = UsageKind.National; break;
                case "COMP": case "COMP-4": case "COMPUTATIONAL": case "COMPUTATIONAL-4": case "BINARY":
                    item.Usage = UsageKind.Binary; break;
                case "COMP-3": case "COMPUTATIONAL-3": case "PACKED-DECIMAL":
                    item.Usage = UsageKind.Packed; break;
                case "COMP-5": case "COMPUTATIONAL-5":
                    item.Usage = UsageKind.NativeBinary; break;
                default:
                    throw err($"この USAGE には対応していません: {up}（浮動小数点・指標・ポインタは未対応）");
            }
            item.UsageExplicit = true;
        }

        /// <summary>集団項目の USAGE・SIGN を下位へ引き継ぎ、PIC N を日本語項目にする。</summary>
        private static void Finish(DataItem item, DataItem? parent)
        {
            if (!item.UsageExplicit && parent != null && parent.Usage != UsageKind.Display)
                item.Usage = parent.Usage;
            if (item.SignClause == null && parent?.SignClause != null) item.SignClause = parent.SignClause;
            if (item.Pic != null)
            {
                if (item.Pic.Category == PicCategory.National) item.Usage = UsageKind.National;
                else if (item.Usage == UsageKind.National) item.Usage = UsageKind.Display;
                if (item.Pic.Category == PicCategory.Numeric && item.Pic.Signed)
                    item.Sign = item.SignClause ?? SignPosition.TrailingOverpunch;
            }
            foreach (var c in item.Children) Finish(c, item);
        }
    }
}
