using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgyDeck
{
    public enum MdBlockKind
    {
        Paragraph,
        Heading,
        CodeBlock,
        HorizontalRule,
        Blockquote,
        List,
        Table
    }

    public enum MdAlign
    {
        Left,
        Center,
        Right
    }

    public enum MdInlineKind
    {
        Text,
        Code,
        Bold,
        Italic,
        BoldItalic,
        Strike,
        Link,
        PartialLink,
        LineBreak
    }

    public class MdInline
    {
        public MdInlineKind Kind;
        public string Text;
        public string Url;
        public bool IsImage;
        public List<MdInline> Children;

        public MdInline(MdInlineKind kind, string text)
        {
            Kind = kind;
            Text = text ?? "";
        }
    }

    public class MdListItem
    {
        public string Raw;
        public int Indent;
        public bool IsTask;
        public bool TaskChecked;
        public bool IsPartialMarker;
        public string Content;
        public List<MdBlock> SubBlocks;

        public MdListItem()
        {
            Raw = "";
            Content = "";
            SubBlocks = new List<MdBlock>();
        }
    }

    public class MdBlock
    {
        public MdBlockKind Kind;
        public string Raw;
        public int Level;
        public string Lang;
        public bool IsUnclosed;
        public bool Ordered;
        public int StartNumber;
        public bool HasTasks;
        public List<MdListItem> Items;
        public List<MdBlock> Children;
        public List<MdAlign> Aligns;
        public List<string[]> Rows;

        public MdBlock(MdBlockKind kind)
        {
            Kind = kind;
            Raw = "";
            Lang = "";
            StartNumber = 1;
        }

        public bool ExactEquals(MdBlock other)
        {
            if (other == null) return false;
            if (Kind != other.Kind) return false;
            if (Level != other.Level) return false;
            if (IsUnclosed != other.IsUnclosed) return false;
            if (Ordered != other.Ordered) return false;
            if (StartNumber != other.StartNumber) return false;
            if (!string.Equals(Lang, other.Lang, StringComparison.Ordinal)) return false;
            return string.Equals(Raw, other.Raw, StringComparison.Ordinal);
        }

        public bool CanUpdateInPlace(MdBlock other)
        {
            if (other == null || Kind != other.Kind) return false;
            if (Kind == MdBlockKind.CodeBlock)
                return true;
            if (Kind == MdBlockKind.Heading)
                return Level == other.Level;
            if (Kind == MdBlockKind.Paragraph)
                return true;
            if (Kind == MdBlockKind.Table)
                return true;
            if (Kind == MdBlockKind.List)
                return Ordered == other.Ordered && StartNumber == other.StartNumber;
            if (Kind == MdBlockKind.Blockquote)
                return true;
            if (Kind == MdBlockKind.HorizontalRule)
                return true;
            return false;
        }
    }

    public static class MarkdownUrlSafety
    {
        public static bool IsSafeUrl(string rawUrl, out string normalized)
        {
            normalized = "";
            if (string.IsNullOrEmpty(rawUrl)) return false;
            string s = rawUrl.Trim();
            if (s.Length == 0 || s.Length > 4096) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < 0x20 || c == 0x7F) return false;
            }

            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (Uri.TryCreate(s, UriKind.Absolute, out uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    normalized = uri.AbsoluteUri;
                    return true;
                }
                return false;
            }

            if (s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (Uri.TryCreate(s, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeMailto)
                {
                    normalized = s;
                    return true;
                }
                return false;
            }

            if (s.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                int hash = s.IndexOf('#');
                string clean = hash >= 0 ? s.Substring(0, hash) : s;
                Uri uri;
                if (Uri.TryCreate(clean, UriKind.Absolute, out uri) && uri.IsFile && !uri.IsUnc)
                {
                    normalized = clean;
                    return true;
                }
                return false;
            }

            return false;
        }

        public static void OpenSafe(string url)
        {
            try
            {
                string safe;
                if (!IsSafeUrl(url, out safe)) return;
                if (safe.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    safe.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    safe.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true });
                }
                else if (safe.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    Uri uri = new Uri(safe);
                    string localPath = uri.LocalPath;
                    if (System.IO.File.Exists(localPath))
                        Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + localPath + "\"") { UseShellExecute = false });
                    else if (System.IO.Directory.Exists(localPath))
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + localPath + "\"") { UseShellExecute = false });
                }
            }
            catch { }
        }
    }

    public static class MarkdownParser
    {
        private const int MaxBlockDepth = 6;
        private const int MaxInlineDepth = 6;

        private static readonly Regex HrRx = new Regex(@"^\s{0,3}([-*_])(?:\s*\1){2,}\s*$", RegexOptions.Compiled);
        private static readonly Regex HeadingWithSpaceRx = new Regex(@"^\s{0,3}(#{1,6})\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex HeadingOnlyRx = new Regex(@"^\s{0,3}#{1,6}\s*$", RegexOptions.Compiled);
        private static readonly Regex UnorderedRx = new Regex(@"^(\s*)([-*+])(?:\s+(.*)|\s*)$", RegexOptions.Compiled);
        private static readonly Regex OrderedRx = new Regex(@"^(\s*)(\d{1,9})([.)])(?:\s+(.*)|\s*)$", RegexOptions.Compiled);
        private static readonly Regex TaskRx = new Regex(@"^\[([ xX])\](?:\s+(.*)|\s*)$", RegexOptions.Compiled);
        private static readonly Regex PartialTaskRx = new Regex(@"^\[(?:[ xX]?)$", RegexOptions.Compiled);
        private static readonly Regex TableSepRx = new Regex(@"^[\s|:\-]+$", RegexOptions.Compiled);
        private static readonly Regex FenceOpenRx = new Regex(@"^\s{0,3}(`{3,}|~{3,})(.*)$", RegexOptions.Compiled);

        public static List<MdBlock> Parse(string markdown, bool isStreaming)
        {
            if (string.IsNullOrEmpty(markdown)) return new List<MdBlock>();
            string normalized = markdown.Replace("\r\n", "\n").Replace("\r", "\n");
            string[] lines = normalized.Split('\n');
            return ParseLines(lines, 0, lines.Length, isStreaming, 0);
        }

        private static List<MdBlock> ParseLines(string[] lines, int start, int end, bool isStreaming, int depth)
        {
            List<MdBlock> blocks = new List<MdBlock>();
            if (depth > MaxBlockDepth) return blocks;

            int i = start;
            while (i < end)
            {
                string line = lines[i];
                string trimmed = line.Trim();
                bool atLastLine = isStreaming && (i == end - 1);

                if (trimmed.Length == 0)
                {
                    i++;
                    continue;
                }

                // Fenced code block (3+ backticks or 3+ tildes)
                Match fm = FenceOpenRx.Match(line);
                if (fm.Success)
                {
                    string fence = fm.Groups[1].Value;
                    char fenceChar = fence[0];
                    int fenceLen = fence.Length;
                    string info = fm.Groups[2].Value.Trim();
                    string lang = ExtractFenceLang(info);

                    // Backticks info string cannot contain backticks (CommonMark) — avoids treating ```foo``` inline code as a fence
                    if (fenceChar == '`' && info.IndexOf('`') >= 0)
                    {
                        // Fall through to paragraph so inline ```code``` renders properly
                    }
                    else
                    {
                        int blockStart = i;
                        i++;
                        StringBuilder codeSb = new StringBuilder();
                        bool closed = false;
                        while (i < end)
                        {
                            if (IsFenceClose(lines[i], fenceChar, fenceLen))
                            {
                                closed = true;
                                i++;
                                break;
                            }
                            if (codeSb.Length > 0) codeSb.Append('\n');
                            codeSb.Append(lines[i]);
                            i++;
                        }

                        MdBlock cb = new MdBlock(MdBlockKind.CodeBlock);
                        cb.Lang = lang;
                        cb.IsUnclosed = !closed;
                        cb.Raw = codeSb.ToString();
                        // Keep blockStart referenced indirectly via Raw; if lang header is still typing with no newline, Raw == "".
                        if (blockStart == end - 1 && isStreaming) cb.IsUnclosed = true;
                        blocks.Add(cb);
                        continue;
                    }
                }

                // Horizontal rule (---, ***, ___, spaced variants)
                if (HrRx.IsMatch(line))
                {
                    MdBlock hr = new MdBlock(MdBlockKind.HorizontalRule);
                    hr.Raw = trimmed;
                    blocks.Add(hr);
                    i++;
                    continue;
                }

                // Headings (# to ######)
                Match hm = HeadingWithSpaceRx.Match(line);
                if (hm.Success)
                {
                    string hText = StripTrailingAtxHashes(hm.Groups[2].Value.Trim());
                    MdBlock hb = new MdBlock(MdBlockKind.Heading);
                    hb.Level = Math.Min(4, hm.Groups[1].Value.Length);
                    if (hm.Groups[1].Value.Length >= 5) hb.Level = 5;
                    hb.Raw = hText;
                    blocks.Add(hb);
                    i++;
                    continue;
                }
                if (atLastLine && HeadingOnlyRx.IsMatch(line))
                {
                    // Avoid flashing raw "###" before heading text arrives while streaming
                    i++;
                    continue;
                }

                // Table (header + separator row, including partial separator row during streaming)
                if (HasUnescapedPipe(trimmed) && i + 1 < end &&
                    IsTableSeparatorLine(lines[i + 1].Trim(), isStreaming && (i + 1 == end - 1)))
                {
                    int tStart = i;
                    List<string[]> rows = new List<string[]>();
                    string[] headerCells = SplitTableRow(trimmed);
                    rows.Add(headerCells);
                    List<MdAlign> aligns = ParseTableAligns(lines[i + 1].Trim(), headerCells.Length);
                    i += 2;
                    while (i < end)
                    {
                        string rt = lines[i].Trim();
                        if (rt.Length == 0 || !HasUnescapedPipe(rt)) break;
                        if (FenceOpenRx.IsMatch(lines[i]) || HeadingWithSpaceRx.IsMatch(lines[i]) || HrRx.IsMatch(lines[i])) break;
                        rows.Add(SplitTableRow(rt));
                        i++;
                    }
                    MdBlock tb = new MdBlock(MdBlockKind.Table);
                    tb.Rows = rows;
                    tb.Aligns = aligns;
                    tb.Raw = JoinLines(lines, tStart, i);
                    blocks.Add(tb);
                    continue;
                }

                // Blockquote (> ...)
                if (IsBlockquoteLine(line))
                {
                    int qStart = i;
                    List<string> inner = new List<string>();
                    while (i < end && IsBlockquoteLine(lines[i]))
                    {
                        inner.Add(StripBlockquotePrefix(lines[i]));
                        i++;
                    }
                    MdBlock qb = new MdBlock(MdBlockKind.Blockquote);
                    qb.Raw = JoinLines(lines, qStart, i);
                    string[] innerArr = inner.ToArray();
                    qb.Children = ParseLines(innerArr, 0, innerArr.Length, isStreaming && (i == end), depth + 1);
                    blocks.Add(qb);
                    continue;
                }

                // List (unordered / ordered / task / nested)
                bool isOrdered;
                int indent, startNum;
                string itemText;
                if (TryParseListLine(line, out isOrdered, out indent, out startNum, out itemText))
                {
                    int lStart = i;
                    MdBlock lb = ParseListBlock(lines, ref i, end, isStreaming, depth, indent, isOrdered, startNum);
                    lb.Raw = JoinLines(lines, lStart, i);
                    // Suppress bare trailing "-"/"*"/"+"/"1." before text arrives while streaming
                    if (lb.Items != null && lb.Items.Count > 0)
                        blocks.Add(lb);
                    continue;
                }

                // Regular paragraph (group contiguous non-special lines)
                StringBuilder pb = new StringBuilder();
                while (i < end)
                {
                    string cur = lines[i];
                    string ct = cur.Trim();
                    if (ct.Length == 0) break;
                    if (IsBlockStart(lines, i, end, isStreaming)) break;
                    if (pb.Length > 0) pb.Append('\n');
                    pb.Append(cur.TrimEnd());
                    i++;
                }

                if (pb.Length > 0)
                {
                    string pRaw = pb.ToString();
                    // If streaming ends on a single trailing lone fence opener like "``", wait cleanly? No, let inline stabilize it.
                    MdBlock para = new MdBlock(MdBlockKind.Paragraph);
                    para.Raw = pRaw;
                    blocks.Add(para);
                }
            }

            return blocks;
        }

        private static bool IsBlockStart(string[] lines, int idx, int end, bool isStreaming)
        {
            string line = lines[idx];
            string ct = line.Trim();
            Match fm = FenceOpenRx.Match(line);
            if (fm.Success)
            {
                string fence = fm.Groups[1].Value;
                string info = fm.Groups[2].Value.Trim();
                if (!(fence[0] == '`' && info.IndexOf('`') >= 0)) return true;
            }
            if (HrRx.IsMatch(line)) return true;
            if (HeadingWithSpaceRx.IsMatch(line)) return true;
            if (isStreaming && idx == end - 1 && HeadingOnlyRx.IsMatch(line)) return true;
            if (IsBlockquoteLine(line)) return true;
            if (HasUnescapedPipe(ct) && idx + 1 < end &&
                IsTableSeparatorLine(lines[idx + 1].Trim(), isStreaming && (idx + 1 == end - 1)))
                return true;
            bool isOrd;
            int ind, sNum;
            string rest;
            if (TryParseListLine(line, out isOrd, out ind, out sNum, out rest))
            {
                // Require at least one char after marker OR be at line end while streaming
                if (rest.Length > 0 || (isStreaming && idx == end - 1)) return true;
            }
            return false;
        }

        private static MdBlock ParseListBlock(string[] lines, ref int i, int end, bool isStreaming, int depth, int baseIndent, bool ordered, int firstNum)
        {
            MdBlock lb = new MdBlock(MdBlockKind.List);
            lb.Ordered = ordered;
            lb.StartNumber = Math.Max(1, firstNum);
            lb.Items = new List<MdListItem>();

            while (i < end)
            {
                string line = lines[i];
                if (line.Trim().Length == 0) break;

                bool itemOrd;
                int itemInd, itemNum;
                string itemContent;
                if (!TryParseListLine(line, out itemOrd, out itemInd, out itemNum, out itemContent))
                    break;

                if (itemInd < baseIndent) break;
                if (itemInd == baseIndent && itemOrd != ordered) break;

                if (itemInd > baseIndent)
                {
                    if (lb.Items.Count == 0) break;
                    MdListItem parent = lb.Items[lb.Items.Count - 1];
                    int subStart = i;
                    MdBlock sub = ParseListBlock(lines, ref i, end, isStreaming, depth + 1, itemInd, itemOrd, itemNum);
                    sub.Raw = JoinLines(lines, subStart, i);
                    if (sub.Items != null && sub.Items.Count > 0)
                        parent.SubBlocks.Add(sub);
                    continue;
                }

                // Same level item
                bool isLastLine = isStreaming && (i == end - 1);
                MdListItem li = new MdListItem();
                li.Indent = itemInd;
                li.Raw = line;

                if (itemContent.Length == 0 && isLastLine)
                {
                    // Avoid ugly empty marker flashing while streaming ("- " / "1. ")
                    i++;
                    break;
                }

                if (!ordered)
                {
                    Match tm = TaskRx.Match(itemContent);
                    if (tm.Success)
                    {
                        li.IsTask = true;
                        li.TaskChecked = tm.Groups[1].Value.Equals("x", StringComparison.OrdinalIgnoreCase);
                        li.Content = tm.Groups[2].Value;
                        lb.HasTasks = true;
                    }
                    else if (isLastLine && PartialTaskRx.IsMatch(itemContent.Trim()))
                    {
                        li.IsTask = true;
                        li.TaskChecked = false;
                        li.IsPartialMarker = true;
                        li.Content = "";
                        lb.HasTasks = true;
                    }
                    else
                    {
                        li.Content = itemContent;
                    }
                }
                else
                {
                    li.Content = itemContent;
                }

                i++;

                // Collect continuation lines (indented non-list lines belonging to this item)
                StringBuilder cont = new StringBuilder(li.Content);
                while (i < end)
                {
                    string next = lines[i];
                    if (next.Trim().Length == 0) break;
                    bool nOrd; int nInd, nNum; string nRest;
                    if (TryParseListLine(next, out nOrd, out nInd, out nNum, out nRest)) break;
                    if (FenceOpenRx.IsMatch(next) || HeadingWithSpaceRx.IsMatch(next) || HrRx.IsMatch(next) || IsBlockquoteLine(next))
                        break;

                    int nextInd = MeasureIndent(next);
                    if (nextInd > baseIndent)
                    {
                        if (cont.Length > 0) cont.Append('\n');
                        cont.Append(next.Trim());
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }
                li.Content = cont.ToString();
                lb.Items.Add(li);
            }

            return lb;
        }

        private static bool TryParseListLine(string line, out bool ordered, out int indent, out int startNum, out string content)
        {
            ordered = false;
            indent = 0;
            startNum = 1;
            content = "";

            Match um = UnorderedRx.Match(line);
            if (um.Success)
            {
                string rawRest = um.Groups[3].Value;
                // Guard against bare "*" or "**" being confused with HR or bold opener
                string leadWs = um.Groups[1].Value;
                int wsAfterMarker = line.Length - (leadWs.Length + 1);
                if (rawRest.Length == 0 && wsAfterMarker == 0) return false;
                if (rawRest.Length > 0 && um.Groups[2].Value == "*" && HrRx.IsMatch(line)) return false;

                ordered = false;
                indent = MeasureIndent(leadWs);
                content = rawRest;
                return true;
            }

            Match om = OrderedRx.Match(line);
            if (om.Success)
            {
                string leadWs = om.Groups[1].Value;
                string numStr = om.Groups[2].Value;
                string rawRest = om.Groups[4].Value;
                if (rawRest.Length == 0 && line.TrimEnd().Length == (leadWs.Length + numStr.Length + 1) && line.EndsWith("."))
                    return false; // wait for space after "1." (don't turn "2024." alone into list)
                int n;
                if (!int.TryParse(numStr, out n)) n = 1;
                ordered = true;
                indent = MeasureIndent(leadWs);
                startNum = n;
                content = rawRest;
                return true;
            }

            return false;
        }

        private static int MeasureIndent(string s)
        {
            int count = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == ' ') count++;
                else if (s[i] == '\t') count += 2;
                else break;
            }
            return count;
        }

        private static bool IsFenceClose(string line, char fenceChar, int minLen)
        {
            int idx = 0;
            int spaces = 0;
            while (idx < line.Length && line[idx] == ' ' && spaces < 3) { idx++; spaces++; }
            int run = 0;
            while (idx < line.Length && line[idx] == fenceChar) { idx++; run++; }
            if (run < minLen) return false;
            while (idx < line.Length)
            {
                if (line[idx] != ' ' && line[idx] != '\t') return false;
                idx++;
            }
            return true;
        }

        private static string ExtractFenceLang(string info)
        {
            if (string.IsNullOrEmpty(info)) return "";
            int sp = info.IndexOfAny(new[] { ' ', '\t', '{', ',' });
            string lang = sp >= 0 ? info.Substring(0, sp) : info;
            return lang.Trim().ToLowerInvariant();
        }

        private static string StripTrailingAtxHashes(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int end = text.Length;
            while (end > 0 && text[end - 1] == '#') end--;
            if (end < text.Length && (end == 0 || text[end - 1] == ' ' || text[end - 1] == '\t'))
                return text.Substring(0, end).TrimEnd();
            return text;
        }

        private static bool IsBlockquoteLine(string line)
        {
            int i = 0;
            while (i < line.Length && i < 3 && line[i] == ' ') i++;
            return i < line.Length && line[i] == '>';
        }

        private static string StripBlockquotePrefix(string line)
        {
            int i = 0;
            while (i < line.Length && i < 3 && line[i] == ' ') i++;
            if (i < line.Length && line[i] == '>') i++;
            if (i < line.Length && line[i] == ' ') i++;
            return line.Substring(i);
        }

        private static bool HasUnescapedPipe(string s)
        {
            bool inCode = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length) { i++; continue; }
                if (c == '`') { inCode = !inCode; continue; }
                if (c == '|' && !inCode) return true;
            }
            return false;
        }

        private static bool IsTableSeparatorLine(string s, bool partialStreaming)
        {
            if (string.IsNullOrEmpty(s)) return false;
            if (!TableSepRx.IsMatch(s)) return false;
            if (partialStreaming)
                return s.IndexOf('-') >= 0 && (s.IndexOf('|') >= 0 || s.StartsWith(":-") || s.StartsWith("-"));
            return s.IndexOf('-') >= 0 && s.IndexOf('|') >= 0 && Regex.IsMatch(s, @"-{1,}");
        }

        private static List<MdAlign> ParseTableAligns(string sepLine, int minCols)
        {
            string[] parts = SplitTableRow(sepLine);
            List<MdAlign> aligns = new List<MdAlign>();
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                bool left = t.StartsWith(":");
                bool right = t.EndsWith(":");
                if (left && right) aligns.Add(MdAlign.Center);
                else if (right) aligns.Add(MdAlign.Right);
                else aligns.Add(MdAlign.Left);
            }
            while (aligns.Count < minCols) aligns.Add(MdAlign.Left);
            return aligns;
        }

        private static string[] SplitTableRow(string s)
        {
            string clean = s.Trim();
            if (clean.StartsWith("|")) clean = clean.Substring(1);
            if (clean.EndsWith("|") && !IsEscapedAt(clean, clean.Length - 1))
                clean = clean.Substring(0, clean.Length - 1);

            List<string> cols = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool inCode = false;
            for (int i = 0; i < clean.Length; i++)
            {
                char c = clean[i];
                if (c == '\\' && i + 1 < clean.Length && clean[i + 1] == '|')
                {
                    cur.Append('|');
                    i++;
                    continue;
                }
                if (c == '`')
                {
                    inCode = !inCode;
                    cur.Append(c);
                    continue;
                }
                if (c == '|' && !inCode)
                {
                    cols.Add(cur.ToString().Trim());
                    cur.Length = 0;
                    continue;
                }
                cur.Append(c);
            }
            cols.Add(cur.ToString().Trim());
            return cols.ToArray();
        }

        private static bool IsEscapedAt(string s, int index)
        {
            int bs = 0;
            for (int i = index - 1; i >= 0 && s[i] == '\\'; i--) bs++;
            return (bs % 2) == 1;
        }

        private static string JoinLines(string[] lines, int start, int end)
        {
            if (start >= end) return "";
            if (end - start == 1) return lines[start];
            StringBuilder sb = new StringBuilder();
            for (int i = start; i < end; i++)
            {
                if (i > start) sb.Append('\n');
                sb.Append(lines[i]);
            }
            return sb.ToString();
        }

        // =========================================================================
        //  INLINE PARSER + STREAMING STABILIZER (O(n), zero backtracking!)
        // =========================================================================
        public static List<MdInline> ParseInlines(string text, bool isStreaming)
        {
            return ParseInlinesCore(text ?? "", isStreaming, 0);
        }

        private static List<MdInline> ParseInlinesCore(string text, bool isStreaming, int depth)
        {
            List<MdInline> outList = new List<MdInline>();
            if (string.IsNullOrEmpty(text)) return outList;
            if (depth > MaxInlineDepth)
            {
                outList.Add(new MdInline(MdInlineKind.Text, text));
                return outList;
            }

            StringBuilder buf = new StringBuilder();
            Action flushBuf = delegate
            {
                if (buf.Length > 0)
                {
                    outList.Add(new MdInline(MdInlineKind.Text, buf.ToString()));
                    buf.Length = 0;
                }
            };

            int len = text.Length;
            int i = 0;
            while (i < len)
            {
                char c = text[i];

                // Explicit newline inside paragraph/cell -> soft/hard LineBreak
                if (c == '\n')
                {
                    flushBuf();
                    outList.Add(new MdInline(MdInlineKind.LineBreak, "\n"));
                    i++;
                    continue;
                }

                // Backslash escape (\*, \_, \`, \[, \~, \\)
                if (c == '\\' && i + 1 < len)
                {
                    char next = text[i + 1];
                    if (next == '\n')
                    {
                        flushBuf();
                        outList.Add(new MdInline(MdInlineKind.LineBreak, "\n"));
                        i += 2;
                        continue;
                    }
                    if (IsEscapable(next))
                    {
                        buf.Append(next);
                        i += 2;
                        continue;
                    }
                }

                // Inline code span (`...` or ``...``)
                if (c == '`')
                {
                    int tickEnd = i;
                    while (tickEnd < len && text[tickEnd] == '`') tickEnd++;
                    int tickLen = tickEnd - i;

                    int closePos = FindClosingBackticks(text, tickEnd, tickLen);
                    if (closePos >= 0)
                    {
                        flushBuf();
                        string code = text.Substring(tickEnd, closePos - tickEnd);
                        if (code.Length >= 2 && code[0] == ' ' && code[code.Length - 1] == ' ' && code.Trim().Length > 0)
                            code = code.Substring(1, code.Length - 2);
                        outList.Add(new MdInline(MdInlineKind.Code, code));
                        i = closePos + tickLen;
                        continue;
                    }
                    else if (isStreaming && tickEnd <= len)
                    {
                        // Stabilize unclosed inline code during streaming!
                        int restLen = len - tickEnd;
                        flushBuf();
                        if (restLen > 0)
                        {
                            // Wait: don't consume a newline-crossing unclosed backtick? Actually keep on same line or all remaining text.
                            string code = text.Substring(tickEnd);
                            // Trim trailing stray backtick if user is mid-typing closing ```
                            if (tickLen >= 2 && code.EndsWith("`")) code = code.TrimEnd('`');
                            if (code.Length > 0)
                                outList.Add(new MdInline(MdInlineKind.Code, code));
                        }
                        i = len;
                        continue;
                    }
                    else
                    {
                        buf.Append(text, i, tickLen);
                        i = tickEnd;
                        continue;
                    }
                }

                // Image ![alt](url) or partial streaming ![alt](...
                if (c == '!' && i + 1 < len && text[i + 1] == '[')
                {
                    int consumed;
                    MdInline imgNode;
                    if (TryParseLinkOrImage(text, i + 1, true, isStreaming, depth, out imgNode, out consumed))
                    {
                        flushBuf();
                        outList.Add(imgNode);
                        i = consumed;
                        continue;
                    }
                }

                // Link [label](url) or partial streaming [label](...
                if (c == '[')
                {
                    int consumed;
                    MdInline linkNode;
                    if (TryParseLinkOrImage(text, i, false, isStreaming, depth, out linkNode, out consumed))
                    {
                        flushBuf();
                        outList.Add(linkNode);
                        i = consumed;
                        continue;
                    }
                }

                // Bare URL (http://, https://, mailto:)
                if ((c == 'h' && (StartsWithOrdinalIgnoreCase(text, i, "https://") || StartsWithOrdinalIgnoreCase(text, i, "http://"))) ||
                    (c == 'm' && StartsWithOrdinalIgnoreCase(text, i, "mailto:")))
                {
                    bool okBoundary = (i == 0 || !char.IsLetterOrDigit(text[i - 1]));
                    if (okBoundary)
                    {
                        int urlEnd = i;
                        while (urlEnd < len && !char.IsWhiteSpace(text[urlEnd]) && text[urlEnd] != '<' && text[urlEnd] != '>' && text[urlEnd] != '"' && text[urlEnd] != '\'')
                            urlEnd++;
                        string candidate = text.Substring(i, urlEnd - i);
                        string trimmedUrl = TrimTrailingUrlPunct(candidate);
                        string safe;
                        if (MarkdownUrlSafety.IsSafeUrl(trimmedUrl, out safe))
                        {
                            flushBuf();
                            MdInline link = new MdInline(MdInlineKind.Link, trimmedUrl);
                            link.Url = safe;
                            outList.Add(link);
                            i += trimmedUrl.Length;
                            continue;
                        }
                    }
                }

                // Strikethrough (~~...~~)
                if (c == '~' && i + 1 < len && text[i + 1] == '~')
                {
                    int runEnd = i;
                    while (runEnd < len && text[runEnd] == '~') runEnd++;
                    int runLen = runEnd - i;
                    if (runLen >= 2)
                    {
                        bool canOpen = CanOpenDelim(text, i, runEnd, '~');
                        if (canOpen)
                        {
                            int closeIdx = FindClosingDelim(text, runEnd, '~', 2);
                            if (closeIdx >= 0)
                            {
                                flushBuf();
                                string inner = text.Substring(runEnd, closeIdx - runEnd);
                                MdInline strike = new MdInline(MdInlineKind.Strike, inner);
                                strike.Children = ParseInlinesCore(inner, false, depth + 1);
                                outList.Add(strike);
                                i = closeIdx + 2;
                                continue;
                            }
                            if (isStreaming)
                            {
                                flushBuf();
                                string inner = text.Substring(runEnd);
                                if (inner.Length > 0)
                                {
                                    // Strip trailing stray single '~' while closing '~~' arrives
                                    if (inner.EndsWith("~") && !inner.EndsWith("~~"))
                                        inner = inner.Substring(0, inner.Length - 1);
                                    if (inner.Length > 0)
                                    {
                                        MdInline strike = new MdInline(MdInlineKind.Strike, inner);
                                        strike.Children = ParseInlinesCore(inner, true, depth + 1);
                                        outList.Add(strike);
                                    }
                                }
                                i = len;
                                continue;
                            }
                        }
                        else if (isStreaming && runEnd == len)
                        {
                            // Dangling "~~" at very end of stream with nothing after -> hide cleanly
                            if (i == 0 || char.IsWhiteSpace(text[i - 1]) || char.IsPunctuation(text[i - 1]))
                            {
                                i = len;
                                continue;
                            }
                        }
                    }
                    buf.Append(text, i, runLen);
                    i = runEnd;
                    continue;
                }

                // Emphasis / Strong / Bold+Italic (* or _)
                if (c == '*' || c == '_')
                {
                    int runEnd = i;
                    while (runEnd < len && text[runEnd] == c) runEnd++;
                    int runLen = runEnd - i;

                    // Trailing dangling marker during streaming (e.g. "Hello **" or "Hello ***")
                    if (isStreaming && runEnd == len && runLen >= 2 &&
                        (i == 0 || char.IsWhiteSpace(text[i - 1]) || char.IsPunctuation(text[i - 1])))
                    {
                        i = len;
                        continue;
                    }
                    if (isStreaming && runEnd == len && runLen == 1 &&
                        (i == 0 || char.IsWhiteSpace(text[i - 1])))
                    {
                        // Dangling single "*" or "_" after whitespace (check "2 * " vs "hello *": keep literal if preceded by digit+space!)
                        if (c == '_' || i < 2 || !EndsWithDigitAndSpace(text, i))
                        {
                            i = len;
                            continue;
                        }
                    }

                    bool canOpen = CanOpenDelim(text, i, runEnd, c);
                    if (canOpen)
                    {
                        // Try matching largest valid emphasis length first (3 -> bold+italic, 2 -> bold, 1 -> italic)
                        int matchLen = 0;
                        int closeIdx = -1;
                        int tryMax = Math.Min(3, runLen);
                        for (int k = tryMax; k >= 1; k--)
                        {
                            int found = FindClosingDelim(text, runEnd, c, k);
                            if (found >= 0)
                            {
                                matchLen = k;
                                closeIdx = found;
                                break;
                            }
                        }

                        if (closeIdx >= 0)
                        {
                            flushBuf();
                            // If runLen > matchLen, keep extra leading delimiter characters inside or before cleanly
                            if (runLen > matchLen)
                            {
                                buf.Append(c, runLen - matchLen);
                                flushBuf();
                            }
                            string inner = text.Substring(runEnd, closeIdx - runEnd);
                            MdInlineKind kind = matchLen == 3 ? MdInlineKind.BoldItalic : (matchLen == 2 ? MdInlineKind.Bold : MdInlineKind.Italic);
                            MdInline node = new MdInline(kind, inner);
                            node.Children = ParseInlinesCore(inner, false, depth + 1);
                            outList.Add(node);
                            i = closeIdx + matchLen;
                            continue;
                        }

                        // No closing delimiter found yet -> if streaming, stabilize smoothly!
                        if (isStreaming && tryMax >= 1)
                        {
                            flushBuf();
                            string inner = text.Substring(runEnd);
                            // Strip partial closing markers at very end (e.g. "**bold*" waiting for second '*')
                            if (tryMax >= 2 && inner.EndsWith(new string(c, 1)) && !inner.EndsWith(new string(c, 2)))
                                inner = inner.Substring(0, inner.Length - 1);
                            else if (tryMax == 3 && inner.EndsWith(new string(c, 2)) && !inner.EndsWith(new string(c, 3)))
                                inner = inner.Substring(0, inner.Length - 2);

                            if (inner.Length > 0)
                            {
                                MdInlineKind kind = tryMax == 3 ? MdInlineKind.BoldItalic : (tryMax == 2 ? MdInlineKind.Bold : MdInlineKind.Italic);
                                MdInline node = new MdInline(kind, inner);
                                node.Children = ParseInlinesCore(inner, true, depth + 1);
                                outList.Add(node);
                            }
                            i = len;
                            continue;
                        }
                    }

                    buf.Append(text, i, runLen);
                    i = runEnd;
                    continue;
                }

                buf.Append(c);
                i++;
            }

            flushBuf();
            return outList;
        }

        private static bool TryParseLinkOrImage(string text, int openBracketIdx, bool isImage, bool isStreaming, int depth, out MdInline node, out int consumedTo)
        {
            node = null;
            consumedTo = openBracketIdx;
            int len = text.Length;

            // Find matching ']' allowing nested brackets and backticks
            int depthBracket = 1;
            int closeBracket = -1;
            bool inCode = false;
            for (int j = openBracketIdx + 1; j < len; j++)
            {
                char ch = text[j];
                if (ch == '\\' && j + 1 < len) { j++; continue; }
                if (ch == '`') { inCode = !inCode; continue; }
                if (inCode) continue;
                if (ch == '[') depthBracket++;
                else if (ch == ']')
                {
                    depthBracket--;
                    if (depthBracket == 0) { closeBracket = j; break; }
                }
            }

            if (closeBracket < 0)
            {
                // Partial image syntax "![Alt" at EOF while streaming
                if (isImage && isStreaming)
                {
                    string alt = text.Substring(openBracketIdx + 1);
                    if (alt.Length == 0)
                    {
                        node = new MdInline(MdInlineKind.Text, "");
                        consumedTo = len;
                        return true;
                    }
                    node = new MdInline(MdInlineKind.PartialLink, alt);
                    node.IsImage = true;
                    consumedTo = len;
                    return true;
                }
                return false;
            }

            string label = text.Substring(openBracketIdx + 1, closeBracket - openBracketIdx - 1);
            if (closeBracket + 1 >= len || text[closeBracket + 1] != '(')
            {
                // Complete [label] without "(" — leave literal so [INFO] / [TODO] / arr[0] stay intact!
                return false;
            }

            // Parse "(url)" allowing balanced parens inside URL
            int urlStart = closeBracket + 2;
            int parenDepth = 1;
            int closeParen = -1;
            for (int j = urlStart; j < len; j++)
            {
                char ch = text[j];
                if (ch == '(') parenDepth++;
                else if (ch == ')')
                {
                    parenDepth--;
                    if (parenDepth == 0) { closeParen = j; break; }
                }
                else if (ch == '\n')
                {
                    // Multi-line URL isn't valid inline link
                    break;
                }
            }

            if (closeParen < 0)
            {
                if (isStreaming)
                {
                    node = new MdInline(MdInlineKind.PartialLink, label);
                    node.IsImage = isImage;
                    node.Children = ParseInlinesCore(label, false, depth + 1);
                    consumedTo = len;
                    return true;
                }
                return false;
            }

            string rawUrl = text.Substring(urlStart, closeParen - urlStart).Trim();
            // Strip optional link title: (https://example.com "Title")
            int spaceIdx = rawUrl.IndexOfAny(new[] { ' ', '\t' });
            if (spaceIdx > 0) rawUrl = rawUrl.Substring(0, spaceIdx).Trim();
            if (rawUrl.StartsWith("<") && rawUrl.EndsWith(">") && rawUrl.Length >= 2)
                rawUrl = rawUrl.Substring(1, rawUrl.Length - 2).Trim();

            string safe;
            if (MarkdownUrlSafety.IsSafeUrl(rawUrl, out safe))
            {
                node = new MdInline(MdInlineKind.Link, label);
                node.Url = safe;
                node.IsImage = isImage;
                node.Children = ParseInlinesCore(label, false, depth + 1);
                consumedTo = closeParen + 1;
                return true;
            }
            else
            {
                // Unsafe scheme (javascript:, data:, vbscript:, etc.) -> render non-clickable label text only!
                node = new MdInline(MdInlineKind.Text, label);
                consumedTo = closeParen + 1;
                return true;
            }
        }

        private static bool CanOpenDelim(string text, int start, int end, char delim)
        {
            if (end >= text.Length) return false;
            char prev = start > 0 ? text[start - 1] : '\0';
            char next = text[end];
            bool hasPrev = start > 0;
            bool nextWs = char.IsWhiteSpace(next);
            if (nextWs) return false;

            bool prevWs = !hasPrev || char.IsWhiteSpace(prev);
            bool prevPunct = hasPrev && IsMdPunctuation(prev);
            bool nextPunct = IsMdPunctuation(next);

            bool leftFlanking = !nextWs && (!nextPunct || prevWs || prevPunct);
            bool rightFlanking = hasPrev && !char.IsWhiteSpace(prev) && (!prevPunct || nextWs || nextPunct);

            if (delim == '_')
            {
                // CommonMark rule: completely protects snake_case, dosya_adı, foo_bar_baz!
                return leftFlanking && (!rightFlanking || prevPunct);
            }
            if (delim == '*')
            {
                // Protect numeric multiplication like 2*3 or 2**3
                if (hasPrev && char.IsDigit(prev) && char.IsDigit(next)) return false;
                return leftFlanking;
            }
            return leftFlanking;
        }

        private static bool CanCloseDelim(string text, int start, int end, char delim)
        {
            if (start == 0) return false;
            char prev = text[start - 1];
            bool hasNext = end < text.Length;
            char next = hasNext ? text[end] : '\0';

            bool prevWs = char.IsWhiteSpace(prev);
            if (prevWs) return false;

            bool nextWs = !hasNext || char.IsWhiteSpace(next);
            bool prevPunct = IsMdPunctuation(prev);
            bool nextPunct = hasNext && IsMdPunctuation(next);

            bool leftFlanking = hasNext && !char.IsWhiteSpace(next) && (!nextPunct || prevWs || prevPunct);
            bool rightFlanking = !prevWs && (!prevPunct || nextWs || nextPunct);

            if (delim == '_')
            {
                return rightFlanking && (!leftFlanking || nextPunct);
            }
            if (delim == '*')
            {
                if (hasNext && char.IsDigit(prev) && char.IsDigit(next)) return false;
                return rightFlanking;
            }
            return rightFlanking;
        }

        private static int FindClosingDelim(string text, int from, char delim, int needLen)
        {
            int len = text.Length;
            int j = from;
            int nestedExact = 0;
            int nestedPair = 0;
            while (j < len)
            {
                char ch = text[j];
                if (ch == '\\' && j + 1 < len) { j += 2; continue; }
                // Skip inline code spans when searching for emphasis closer
                if (ch == '`')
                {
                    int te = j;
                    while (te < len && text[te] == '`') te++;
                    int close = FindClosingBackticks(text, te, te - j);
                    if (close >= 0) { j = close + (te - j); continue; }
                    // Unclosed code span consumes to end
                    return -1;
                }
                if (ch == delim)
                {
                    int re = j;
                    while (re < len && text[re] == delim) re++;
                    int runLen = re - j;
                    bool canOpen = CanOpenDelim(text, j, re, delim);
                    bool canClose = CanCloseDelim(text, j, re, delim);

                    // Skip balanced nested double delimiters when searching for a single opener (e.g. *a **b** c*)
                    if (needLen == 1 && runLen == 2)
                    {
                        if (canOpen && !canClose) { nestedPair++; j = re; continue; }
                        if (canClose && nestedPair > 0) { nestedPair--; j = re; continue; }
                        if (canOpen && canClose) { j = re; continue; }
                    }
                    // Skip balanced nested single delimiters when searching for a double opener (e.g. **a *b* c**)
                    if (needLen == 2 && runLen == 1)
                    {
                        if (canOpen && !canClose) { nestedExact++; j = re; continue; }
                        if (canClose && nestedExact > 0) { nestedExact--; j = re; continue; }
                    }

                    if (runLen >= needLen && canClose && j > from)
                    {
                        return j;
                    }
                    j = re;
                    continue;
                }
                j++;
            }
            return -1;
        }

        private static int FindClosingBackticks(string text, int from, int tickLen)
        {
            int len = text.Length;
            int j = from;
            while (j < len)
            {
                if (text[j] == '`')
                {
                    int te = j;
                    while (te < len && text[te] == '`') te++;
                    if (te - j == tickLen) return j;
                    j = te;
                    continue;
                }
                j++;
            }
            return -1;
        }

        private static bool IsMdPunctuation(char c)
        {
            return char.IsPunctuation(c) || c == '$' || c == '+' || c == '<' || c == '=' || c == '>' || c == '^' || c == '`' || c == '|' || c == '~';
        }

        private static bool IsEscapable(char c)
        {
            return c == '\\' || c == '`' || c == '*' || c == '_' || c == '{' || c == '}' ||
                   c == '[' || c == ']' || c == '(' || c == ')' || c == '#' || c == '+' ||
                   c == '-' || c == '.' || c == '!' || c == '|' || c == '~' || c == '>';
        }

        private static bool EndsWithDigitAndSpace(string text, int idx)
        {
            int k = idx - 1;
            while (k >= 0 && text[k] == ' ') k--;
            return k >= 0 && char.IsDigit(text[k]);
        }

        private static bool StartsWithOrdinalIgnoreCase(string s, int offset, string prefix)
        {
            if (offset + prefix.Length > s.Length) return false;
            return string.Compare(s, offset, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static string TrimTrailingUrlPunct(string url)
        {
            int end = url.Length;
            while (end > 0)
            {
                char ch = url[end - 1];
                if (ch == '.' || ch == ',' || ch == ';' || ch == ':' || ch == '!' || ch == '?' || ch == ']')
                {
                    end--;
                }
                else if (ch == ')')
                {
                    int open = 0, close = 0;
                    for (int k = 0; k < end; k++)
                    {
                        if (url[k] == '(') open++;
                        else if (url[k] == ')') close++;
                    }
                    if (close > open) end--;
                    else break;
                }
                else break;
            }
            return url.Substring(0, end);
        }

        // Plain-text stabilized serializer for non-WPF unit checks and clean previews
        public static string FlattenInlines(List<MdInline> inlines)
        {
            if (inlines == null || inlines.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            FlattenInlinesInto(inlines, sb);
            return sb.ToString();
        }

        private static void FlattenInlinesInto(List<MdInline> inlines, StringBuilder sb)
        {
            for (int i = 0; i < inlines.Count; i++)
            {
                MdInline n = inlines[i];
                if (n.Kind == MdInlineKind.LineBreak)
                {
                    sb.Append(' ');
                }
                else if (n.Children != null && n.Children.Count > 0)
                {
                    FlattenInlinesInto(n.Children, sb);
                }
                else
                {
                    sb.Append(n.Text);
                }
            }
        }
    }

    public sealed class MarkdownStreamRenderer
    {
        private sealed class RenderedBlock
        {
            public MdBlock Data;
            public Block WpfBlock;

            // Live handles for in-place zero-flicker updates
            public TextBox CodeBox;
            public TextBlock LangLabel;
            public TextBlock LiveTag;
            public string[] CodeRef; // mutable single-element ref captured by Copy button
            public Paragraph TextPara;
            public Grid TableGrid;
            public Border TableOuter;
            public ScrollViewer TableScroll;
            public int TableColCount;
            public int TableRenderedRows;
            public double[] TableColNatural;
            public double[] TableColMin;
            public double TablePadX;
            public double TableLastAvailWidth = -1;
            public double TableLastClipW = -1;
            public double TableLastClipH = -1;
            public ListWpfRef ListRef;
            public Section QuoteSection;
            public List<RenderedBlock> QuoteChildren;
        }

        private sealed class ListWpfRef
        {
            public List List;
            public List<ListItem> Items = new List<ListItem>();
            public List<Paragraph> ItemParas = new List<Paragraph>();
            public List<string> ItemRaws = new List<string>();
        }

        public FlowDocument Document { get; private set; }
        private ThemePalette _palette;
        private readonly List<RenderedBlock> _rendered = new List<RenderedBlock>();
        private string _lastMarkdown = null;
        private bool _lastStreaming = false;
        private string _lastPlaceholder = null;
        private Paragraph _placeholderPara = null;

        public MarkdownStreamRenderer(ThemePalette palette)
        {
            _palette = palette;
            Document = CreateDoc(palette);
        }

        private static FlowDocument CreateDoc(ThemePalette p)
        {
            FlowDocument doc = new FlowDocument();
            doc.PagePadding = new Thickness(0);
            doc.FontFamily = Themes.UiFont();
            doc.FontSize = 12.2;
            doc.Foreground = p.InkSoft;
            doc.LineHeight = 18.6;
            doc.TextAlignment = TextAlignment.Left;
            return doc;
        }

        public void UpdatePalette(ThemePalette palette)
        {
            if (palette == null || (_palette != null && _palette.Key == palette.Key)) return;
            _palette = palette;
            Document.Foreground = _palette.InkSoft;
            string prevMd = _lastMarkdown;
            bool prevStream = _lastStreaming;
            string prevPh = _lastPlaceholder;
            _rendered.Clear();
            Document.Blocks.Clear();
            _placeholderPara = null;
            _lastMarkdown = null;
            if (prevMd != null) Update(prevMd, prevStream, prevPh);
        }

        public void Update(string markdown, bool isStreaming, string emptyPlaceholder)
        {
            string md = markdown ?? "";
            if (_lastMarkdown == md && _lastStreaming == isStreaming && _lastPlaceholder == emptyPlaceholder)
                return;

            bool prevStreaming = _lastStreaming;
            _lastMarkdown = md;
            _lastStreaming = isStreaming;
            _lastPlaceholder = emptyPlaceholder;

            if (md.Length == 0)
            {
                _rendered.Clear();
                Document.Blocks.Clear();
                if (!string.IsNullOrEmpty(emptyPlaceholder))
                {
                    if (_placeholderPara == null)
                    {
                        _placeholderPara = new Paragraph
                        {
                            Margin = new Thickness(0, 2, 0, 4),
                            FontSize = 11.8
                        };
                    }
                    _placeholderPara.Inlines.Clear();
                    _placeholderPara.Foreground = _palette.Muted;
                    _placeholderPara.Inlines.Add(new Run(emptyPlaceholder));
                    Document.Blocks.Add(_placeholderPara);
                }
                return;
            }

            if (_placeholderPara != null && Document.Blocks.Contains(_placeholderPara))
            {
                Document.Blocks.Remove(_placeholderPara);
            }

            List<MdBlock> blocks = MarkdownParser.Parse(md, isStreaming);
            UpdateBlockList(Document.Blocks, _rendered, blocks, prevStreaming, isStreaming, 0);
        }

        private void UpdateBlockList(BlockCollection target, List<RenderedBlock> cache, List<MdBlock> blocks, bool prevStreaming, bool isStreaming, int depth)
        {
            if (blocks.Count == 0)
            {
                for (int r = cache.Count - 1; r >= 0; r--)
                    target.Remove(cache[r].WpfBlock);
                cache.Clear();
                return;
            }

            int common = 0;
            int minCount = Math.Min(cache.Count, blocks.Count);
            while (common < minCount)
            {
                bool isOldTail = (common == cache.Count - 1);
                bool isNewTail = (common == blocks.Count - 1);
                // Previously-tail block might have carried the streaming cursor, so only skip if neither tail had/has cursor change
                bool tailFlagChanged = (isOldTail && prevStreaming) || (isNewTail && isStreaming);
                if (!tailFlagChanged && cache[common].Data.ExactEquals(blocks[common]))
                {
                    common++;
                }
                else
                {
                    break;
                }
            }

            // Fast path: update matching trailing/active block in place! (preserves TextBox selection, scroll, zero flicker!)
            if (common < blocks.Count && common < cache.Count && cache[common].Data.CanUpdateInPlace(blocks[common]))
            {
                bool isLastBlock = (common == blocks.Count - 1);
                if (TryUpdateBlockInPlace(cache[common], blocks[common], prevStreaming && (common == cache.Count - 1), isStreaming && isLastBlock, isStreaming, depth))
                {
                    cache[common].Data = blocks[common];
                    common++;
                }
            }

            // Remove stale blocks from `common` onward
            while (cache.Count > common)
            {
                RenderedBlock rem = cache[cache.Count - 1];
                target.Remove(rem.WpfBlock);
                cache.RemoveAt(cache.Count - 1);
            }

            // Build & append new blocks
            for (int i = common; i < blocks.Count; i++)
            {
                bool isLastBlock = (i == blocks.Count - 1);
                RenderedBlock rb = BuildRenderedBlock(blocks[i], isStreaming && isLastBlock, isStreaming, depth);
                cache.Add(rb);
                target.Add(rb.WpfBlock);
            }
        }

        private bool TryUpdateBlockInPlace(RenderedBlock rb, MdBlock nb, bool prevCursorHere, bool showCursorHere, bool isStreaming, int depth)
        {
            if (nb.Kind == MdBlockKind.CodeBlock && rb.CodeBox != null)
            {
                if (rb.CodeRef != null) rb.CodeRef[0] = nb.Raw;
                if (rb.CodeBox.Text != nb.Raw) rb.CodeBox.Text = nb.Raw;
                if (rb.LangLabel != null)
                {
                    string lbl = string.IsNullOrEmpty(nb.Lang) ? "code" : nb.Lang;
                    if (rb.LangLabel.Text != lbl) rb.LangLabel.Text = lbl;
                }
                if (rb.LiveTag != null)
                    rb.LiveTag.Visibility = (isStreaming && nb.IsUnclosed) ? Visibility.Visible : Visibility.Collapsed;
                return true;
            }

            if (nb.Kind == MdBlockKind.Paragraph && rb.TextPara != null)
            {
                PopulateInlines(rb.TextPara.Inlines, nb.Raw, isStreaming, showCursorHere);
                return true;
            }

            if (nb.Kind == MdBlockKind.Heading && rb.TextPara != null)
            {
                PopulateInlines(rb.TextPara.Inlines, nb.Raw, isStreaming, showCursorHere);
                return true;
            }

            if (nb.Kind == MdBlockKind.HorizontalRule)
            {
                return true;
            }

            if (nb.Kind == MdBlockKind.Blockquote && rb.QuoteSection != null && rb.QuoteChildren != null)
            {
                UpdateBlockList(rb.QuoteSection.Blocks, rb.QuoteChildren, nb.Children ?? new List<MdBlock>(), prevCursorHere, showCursorHere, depth + 1);
                return true;
            }

            if (nb.Kind == MdBlockKind.Table && rb.TableGrid != null)
            {
                List<string[]> rows = nb.Rows ?? new List<string[]>();
                int cols = 0;
                for (int r = 0; r < rows.Count; r++)
                    if (rows[r].Length > cols) cols = rows[r].Length;
                if (cols != rb.TableColCount) return false; // column count changed -> rebuild table cleanly
                UpdateTableRows(rb, rows, nb.Aligns, isStreaming, showCursorHere);
                return true;
            }

            if (nb.Kind == MdBlockKind.List && rb.ListRef != null)
            {
                List<MdListItem> items = nb.Items ?? new List<MdListItem>();
                if (items.Count < rb.ListRef.Items.Count) return false;
                // Keep all unchanged earlier list items untouched; update only trailing/changed items!
                for (int i = 0; i < items.Count; i++)
                {
                    bool itemIsLast = (i == items.Count - 1);
                    bool itemCursor = showCursorHere && itemIsLast && items[i].SubBlocks.Count == 0;
                    if (i < rb.ListRef.Items.Count)
                    {
                        if (items[i].Raw != rb.ListRef.ItemRaws[i] || itemIsLast)
                        {
                            // If nested subblocks changed, rebuild this list cleanly
                            if (items[i].SubBlocks.Count > 0) return false;
                            Paragraph p = rb.ListRef.ItemParas[i];
                            if (p == null) return false;
                            PopulateListItemPara(p, items[i], isStreaming, itemCursor);
                            rb.ListRef.ItemRaws[i] = items[i].Raw;
                        }
                    }
                    else
                    {
                        ListItem li = BuildListItem(items[i], isStreaming, showCursorHere && itemIsLast, depth, rb.ListRef);
                        rb.ListRef.List.ListItems.Add(li);
                    }
                }
                return true;
            }

            return false;
        }

        private RenderedBlock BuildRenderedBlock(MdBlock b, bool showCursorHere, bool isStreaming, int depth)
        {
            ThemePalette p = _palette;
            RenderedBlock rb = new RenderedBlock { Data = b };

            if (b.Kind == MdBlockKind.CodeBlock)
            {
                BuildCodeBlock(rb, b, isStreaming, p);
                return rb;
            }

            if (b.Kind == MdBlockKind.HorizontalRule)
            {
                Border hr = new Border
                {
                    Height = 1,
                    Background = p.BorderSoft,
                    Margin = new Thickness(0, 7, 0, 7)
                };
                rb.WpfBlock = new BlockUIContainer(hr) { Margin = new Thickness(0) };
                return rb;
            }

            if (b.Kind == MdBlockKind.Heading)
            {
                Paragraph hp = new Paragraph
                {
                    Foreground = p.Ink,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = b.Level <= 2 ? Themes.DisplayFont() : Themes.UiFont(),
                    FontSize = b.Level == 1 ? 15.8 : (b.Level == 2 ? 14.0 : (b.Level == 3 ? 12.8 : (b.Level == 4 ? 12.2 : 11.6))),
                    LineHeight = b.Level == 1 ? 21.0 : (b.Level == 2 ? 19.5 : 18.0),
                    Margin = new Thickness(0, b.Level == 1 ? 6 : 8, 0, 3)
                };
                PopulateInlines(hp.Inlines, b.Raw, isStreaming, showCursorHere);
                rb.TextPara = hp;
                rb.WpfBlock = hp;
                return rb;
            }

            if (b.Kind == MdBlockKind.Table)
            {
                BuildTableBlock(rb, b, isStreaming, showCursorHere, p);
                return rb;
            }

            if (b.Kind == MdBlockKind.Blockquote)
            {
                Section sec = new Section
                {
                    Margin = new Thickness(0, 4, 0, 6),
                    Padding = new Thickness(10, 4, 8, 4),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    BorderBrush = p.Accent,
                    Background = ThemePalette.MakeAlpha(p.SurfaceAltColor, 130),
                    Foreground = p.InkSoft
                };
                List<RenderedBlock> childCache = new List<RenderedBlock>();
                UpdateBlockList(sec.Blocks, childCache, b.Children ?? new List<MdBlock>(), false, showCursorHere, depth + 1);
                rb.QuoteSection = sec;
                rb.QuoteChildren = childCache;
                rb.WpfBlock = sec;
                return rb;
            }

            if (b.Kind == MdBlockKind.List)
            {
                List list = new List();
                list.MarkerStyle = b.Ordered ? TextMarkerStyle.Decimal : (b.HasTasks ? TextMarkerStyle.None : TextMarkerStyle.Disc);
                list.StartIndex = Math.Max(1, b.StartNumber);
                list.MarkerOffset = 6;
                list.Padding = new Thickness(b.HasTasks ? 2 : (b.Ordered ? 22 : 18), 0, 0, 0);
                list.Margin = new Thickness(0, depth == 0 ? 2 : 1, 0, depth == 0 ? 6 : 2);

                ListWpfRef lr = new ListWpfRef { List = list };
                List<MdListItem> items = b.Items ?? new List<MdListItem>();
                for (int i = 0; i < items.Count; i++)
                {
                    bool itemIsLast = (i == items.Count - 1);
                    ListItem li = BuildListItem(items[i], isStreaming, showCursorHere && itemIsLast, depth, lr);
                    list.ListItems.Add(li);
                }
                rb.ListRef = lr;
                rb.WpfBlock = list;
                return rb;
            }

            // Default: Paragraph
            Paragraph para = new Paragraph
            {
                Margin = new Thickness(0, depth == 0 ? 1 : 0, 0, depth == 0 ? 6 : 3),
                Foreground = p.InkSoft
            };
            PopulateInlines(para.Inlines, b.Raw, isStreaming, showCursorHere);
            rb.TextPara = para;
            rb.WpfBlock = para;
            return rb;
        }

        private ListItem BuildListItem(MdListItem item, bool isStreaming, bool showCursorHere, int depth, ListWpfRef lr)
        {
            ListItem li = new ListItem { Margin = new Thickness(0, 1, 0, 2) };
            Paragraph lp = new Paragraph { Margin = new Thickness(0) };
            bool cursorOnMain = showCursorHere && item.SubBlocks.Count == 0;
            PopulateListItemPara(lp, item, isStreaming, cursorOnMain);
            li.Blocks.Add(lp);

            if (item.SubBlocks != null && item.SubBlocks.Count > 0)
            {
                for (int s = 0; s < item.SubBlocks.Count; s++)
                {
                    bool lastSub = (s == item.SubBlocks.Count - 1);
                    RenderedBlock subRb = BuildRenderedBlock(item.SubBlocks[s], showCursorHere && lastSub, isStreaming, depth + 1);
                    li.Blocks.Add(subRb.WpfBlock);
                }
            }

            lr.Items.Add(item.SubBlocks.Count == 0 ? li : null);
            lr.ItemParas.Add(item.SubBlocks.Count == 0 ? lp : null);
            lr.ItemRaws.Add(item.Raw);
            return li;
        }

        private void PopulateListItemPara(Paragraph p, MdListItem item, bool isStreaming, bool showCursor)
        {
            p.Inlines.Clear();
            if (item.IsTask)
            {
                Run box = new Run(item.TaskChecked ? "\u2611 " : "\u2610 ")
                {
                    Foreground = item.TaskChecked ? _palette.Ok : _palette.Muted,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12.2
                };
                p.Inlines.Add(box);
                if (!string.IsNullOrEmpty(item.Content))
                {
                    Span span = new Span();
                    if (item.TaskChecked)
                    {
                        span.Foreground = _palette.Muted;
                        span.TextDecorations = TextDecorations.Strikethrough;
                    }
                    AddInlinesTo(span.Inlines, item.Content, _palette, isStreaming);
                    p.Inlines.Add(span);
                }
                if (showCursor) p.Inlines.Add(MakeCursorRun(_palette));
            }
            else
            {
                AddInlinesTo(p.Inlines, item.Content, _palette, isStreaming);
                if (showCursor) p.Inlines.Add(MakeCursorRun(_palette));
            }
        }

        private void BuildCodeBlock(RenderedBlock rb, MdBlock b, bool isStreaming, ThemePalette p)
        {
            Border outer = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = p.CodeBg,
                BorderBrush = p.BorderSoft,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 4, 0, 8)
            };

            DockPanel dock = new DockPanel();
            Border hdr = new Border
            {
                Padding = new Thickness(9, 3.5, 7, 3.5),
                Background = ThemePalette.MakeAlpha(p.SurfaceAltColor, p.IsDark ? (byte)95 : (byte)110),
                BorderBrush = p.BorderSoft,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(6, 6, 0, 0)
            };
            DockPanel.SetDock(hdr, Dock.Top);

            DockPanel hdrRow = new DockPanel();
            TextBlock copyBtn = new TextBlock
            {
                Text = "Copy",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = p.Accent,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(5, 1, 5, 1)
            };
            DockPanel.SetDock(copyBtn, Dock.Right);

            string[] codeRef = new string[] { b.Raw };
            DispatcherTimer resetTimer = null;
            copyBtn.MouseEnter += delegate { copyBtn.Opacity = 0.78; };
            copyBtn.MouseLeave += delegate { copyBtn.Opacity = 1.0; };
            copyBtn.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                try
                {
                    Clipboard.SetText(codeRef[0] ?? "");
                    copyBtn.Text = "Copied \u2713";
                    copyBtn.Foreground = p.Ok;
                    if (resetTimer == null)
                    {
                        resetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                        resetTimer.Tick += delegate
                        {
                            resetTimer.Stop();
                            copyBtn.Text = "Copy";
                            copyBtn.Foreground = p.Accent;
                        };
                    }
                    resetTimer.Stop();
                    resetTimer.Start();
                }
                catch { }
                e.Handled = true;
            };

            StackPanel leftInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            TextBlock lbl = new TextBlock
            {
                Text = string.IsNullOrEmpty(b.Lang) ? "code" : b.Lang,
                FontFamily = Themes.MonoFont(),
                FontSize = 10,
                FontWeight = FontWeights.Medium,
                Foreground = p.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextBlock liveTag = new TextBlock
            {
                Text = " \u00B7 streaming",
                FontFamily = Themes.MonoFont(),
                FontSize = 9.2,
                Foreground = p.Accent,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = (isStreaming && b.IsUnclosed) ? Visibility.Visible : Visibility.Collapsed
            };
            leftInfo.Children.Add(lbl);
            leftInfo.Children.Add(liveTag);

            hdrRow.Children.Add(copyBtn);
            hdrRow.Children.Add(leftInfo);
            hdr.Child = hdrRow;
            dock.Children.Add(hdr);

            TextBox tb = new TextBox
            {
                Text = b.Raw,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = p.CodeInk,
                FontFamily = Themes.MonoFont(),
                FontSize = 10.9,
                Padding = new Thickness(9, 6, 9, 7),
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            dock.Children.Add(tb);
            outer.Child = dock;

            rb.CodeBox = tb;
            rb.LangLabel = lbl;
            rb.LiveTag = liveTag;
            rb.CodeRef = codeRef;
            rb.WpfBlock = new BlockUIContainer(outer) { Margin = new Thickness(0) };
        }

        private void BuildTableBlock(RenderedBlock rb, MdBlock b, bool isStreaming, bool showCursorHere, ThemePalette p)
        {
            List<string[]> rows = b.Rows ?? new List<string[]>();
            int cols = 0;
            for (int r = 0; r < rows.Count; r++)
                if (rows[r].Length > cols) cols = rows[r].Length;
            if (cols == 0) cols = 1;

            Border outer = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderBrush = p.BorderSoft,
                BorderThickness = new Thickness(1),
                Background = p.Surface,
                Margin = new Thickness(0, 4, 0, 8),
                SnapsToDevicePixels = true
            };

            ScrollViewer sv = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false
            };
            sv.PreviewMouseWheel += delegate(object s, MouseWheelEventArgs e)
            {
                if (sv.ScrollableWidth > 0.5 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    double target = sv.HorizontalOffset - (e.Delta / 120.0) * 48.0;
                    if (target < 0) target = 0;
                    else if (target > sv.ScrollableWidth) target = sv.ScrollableWidth;
                    sv.ScrollToHorizontalOffset(target);
                    e.Handled = true;
                }
            };

            Grid grid = new Grid();
            for (int c = 0; c < cols; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            sv.Content = grid;
            outer.Child = sv;

            rb.TableOuter = outer;
            rb.TableScroll = sv;
            rb.TableGrid = grid;
            rb.TableColCount = cols;
            rb.TableRenderedRows = 0;
            rb.TablePadX = cols >= 5 ? 4.5 : (cols == 4 ? 5.5 : 7.0);
            rb.WpfBlock = new BlockUIContainer(outer) { Margin = new Thickness(0) };

            outer.SizeChanged += delegate
            {
                UpdateTableClip(rb);
                ApplyTableSizing(rb, false);
            };

            UpdateTableRows(rb, rows, b.Aligns, isStreaming, showCursorHere);
        }

        private void UpdateTableRows(RenderedBlock rb, List<string[]> rows, List<MdAlign> aligns, bool isStreaming, bool showCursorHere)
        {
            ThemePalette p = _palette;
            Grid grid = rb.TableGrid;
            int cols = rb.TableColCount;
            double padX = rb.TablePadX;
            double fontSize = cols >= 5 ? 10.2 : (cols == 4 ? 10.5 : 11.0);
            double lineHeight = cols >= 5 ? 14.2 : (cols == 4 ? 14.8 : 15.8);

            // Keep previously finalized rows untouched; only refresh last existing row + append new rows!
            int startRow = Math.Max(0, rb.TableRenderedRows - 1);
            if (rows.Count < rb.TableRenderedRows)
            {
                grid.Children.Clear();
                grid.RowDefinitions.Clear();
                rb.TableRenderedRows = 0;
                startRow = 0;
            }
            else if (startRow < rb.TableRenderedRows)
            {
                // Remove cells from startRow onward so borders & trailing cursor refresh cleanly
                for (int i = grid.Children.Count - 1; i >= 0; i--)
                {
                    UIElement child = grid.Children[i];
                    if (Grid.GetRow(child) >= startRow) grid.Children.RemoveAt(i);
                }
            }

            while (grid.RowDefinitions.Count < rows.Count)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int r = startRow; r < rows.Count; r++)
            {
                bool isHdr = (r == 0);
                bool isLastRow = (r == rows.Count - 1);
                Brush rowBg = isHdr
                    ? (Brush)p.SurfaceAlt
                    : ((r % 2 == 0) ? (Brush)ThemePalette.MakeAlpha(p.SurfaceAltColor, 65) : Brushes.Transparent);

                for (int c = 0; c < cols; c++)
                {
                    string val = (c < rows[r].Length) ? rows[r][c] : "";
                    MdAlign al = (aligns != null && c < aligns.Count) ? aligns[c] : MdAlign.Left;
                    bool showCellCursor = showCursorHere && isLastRow && (c == Math.Max(0, rows[r].Length - 1));

                    Border cellBorder = new Border
                    {
                        Background = rowBg,
                        BorderBrush = p.BorderSoft,
                        BorderThickness = new Thickness(0, 0, c < cols - 1 ? 1 : 0, isLastRow ? 0 : 1),
                        Padding = new Thickness(padX, 4.5, padX, 4.5)
                    };

                    TextBlock tb = new TextBlock
                    {
                        FontFamily = Themes.UiFont(),
                        FontSize = fontSize,
                        LineHeight = lineHeight,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = isHdr ? p.Ink : p.InkSoft,
                        FontWeight = isHdr ? FontWeights.SemiBold : FontWeights.Normal,
                        TextAlignment = al == MdAlign.Center ? TextAlignment.Center : (al == MdAlign.Right ? TextAlignment.Right : TextAlignment.Left)
                    };
                    AddInlinesTo(tb.Inlines, val, p, isStreaming);
                    if (showCellCursor) tb.Inlines.Add(MakeCursorRun(p));
                    cellBorder.Child = tb;
                    Grid.SetRow(cellBorder, r);
                    Grid.SetColumn(cellBorder, c);
                    grid.Children.Add(cellBorder);
                }
            }

            rb.TableRenderedRows = rows.Count;
            ComputeTableColumnMetrics(rb, rows, fontSize, isStreaming);
            ApplyTableSizing(rb, true);
            UpdateTableClip(rb);
        }

        private static void ComputeTableColumnMetrics(RenderedBlock rb, List<string[]> rows, double fontSize, bool isStreaming)
        {
            int cols = rb.TableColCount;
            double[] nat = new double[cols];
            double[] minW = new double[cols];
            double padTotal = rb.TablePadX * 2.0 + 3.0; // padding + border/rounding cushion
            double floorW = Math.Max(34.0, padTotal + 18.0);
            const double maxMinWordCap = 128.0;

            FontFamily uiFont = Themes.UiFont();
            FontFamily monoFont = Themes.MonoFont();

            for (int r = 0; r < rows.Count; r++)
            {
                bool isHdr = (r == 0);
                for (int c = 0; c < cols; c++)
                {
                    string val = (c < rows[r].Length) ? rows[r][c] : "";
                    if (string.IsNullOrEmpty(val)) continue;

                    double maxLineW = 0.0;
                    double curLineW = 0.0;
                    double curWordW = 0.0;
                    double maxWordW = 0.0;

                    List<MdInline> tokens = MarkdownParser.ParseInlines(val, isStreaming);
                    MeasureTableInlines(tokens, isHdr, false, uiFont, monoFont, fontSize,
                        ref curLineW, ref maxLineW, ref curWordW, ref maxWordW);
                    if (curLineW > maxLineW) maxLineW = curLineW;
                    if (curWordW > maxWordW) maxWordW = curWordW;

                    double cellNat = Math.Ceiling(maxLineW + padTotal);
                    double cellMin = Math.Ceiling(maxWordW + padTotal);
                    if (cellNat > nat[c]) nat[c] = cellNat;
                    if (cellMin > minW[c]) minW[c] = cellMin;
                }
            }

            for (int c = 0; c < cols; c++)
            {
                if (nat[c] < 24.0) nat[c] = 24.0;
                double targetMin = Math.Max(minW[c], floorW);
                if (targetMin > nat[c]) targetMin = nat[c];
                if (targetMin > maxMinWordCap) targetMin = maxMinWordCap;
                minW[c] = targetMin;
            }

            rb.TableColNatural = nat;
            rb.TableColMin = minW;
        }

        private static void MeasureTableInlines(
            List<MdInline> tokens,
            bool bold,
            bool italic,
            FontFamily uiFont,
            FontFamily monoFont,
            double fontSize,
            ref double curLineW,
            ref double maxLineW,
            ref double curWordW,
            ref double maxWordW)
        {
            if (tokens == null) return;
            for (int i = 0; i < tokens.Count; i++)
            {
                MdInline tok = tokens[i];
                if (tok.Kind == MdInlineKind.LineBreak)
                {
                    if (curLineW > maxLineW) maxLineW = curLineW;
                    if (curWordW > maxWordW) maxWordW = curWordW;
                    curLineW = 0.0;
                    curWordW = 0.0;
                    continue;
                }

                bool b = bold || tok.Kind == MdInlineKind.Bold || tok.Kind == MdInlineKind.BoldItalic;
                bool it = italic || tok.Kind == MdInlineKind.Italic || tok.Kind == MdInlineKind.BoldItalic;

                if (tok.Children != null && tok.Children.Count > 0 && !tok.IsImage)
                {
                    MeasureTableInlines(tok.Children, b, it, uiFont, monoFont, fontSize,
                        ref curLineW, ref maxLineW, ref curWordW, ref maxWordW);
                    continue;
                }

                string text = tok.IsImage
                    ? (string.IsNullOrEmpty(tok.Text) ? "Image" : ("[Image: " + tok.Text + "]"))
                    : (tok.Text ?? "");
                if (text.Length == 0) continue;

                bool isCode = (tok.Kind == MdInlineKind.Code);
                Typeface tf = new Typeface(
                    isCode ? monoFont : uiFont,
                    it ? FontStyles.Italic : FontStyles.Normal,
                    b ? FontWeights.SemiBold : FontWeights.Normal,
                    FontStretches.Normal);
                double em = isCode ? Math.Max(9.0, fontSize - 0.2) : fontSize;

                curLineW += MeasureTextWidth(text, tf, em);

                int idx = 0;
                while (idx < text.Length)
                {
                    if (char.IsWhiteSpace(text[idx]))
                    {
                        if (curWordW > maxWordW) maxWordW = curWordW;
                        curWordW = 0.0;
                        while (idx < text.Length && char.IsWhiteSpace(text[idx])) idx++;
                    }
                    else
                    {
                        int start = idx;
                        while (idx < text.Length && !char.IsWhiteSpace(text[idx])) idx++;
                        string word = text.Substring(start, idx - start);
                        curWordW += MeasureTextWidth(word, tf, em);
                    }
                }
            }
        }

        private static double MeasureTextWidth(string text, Typeface typeface, double emSize)
        {
            if (string.IsNullOrEmpty(text)) return 0.0;
            FormattedText ft = new FormattedText(
                text,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                typeface,
                emSize,
                Brushes.Black);
            return ft.WidthIncludingTrailingWhitespace;
        }

        private static void ApplyTableSizing(RenderedBlock rb, bool force)
        {
            if (rb == null || rb.TableGrid == null || rb.TableOuter == null || rb.TableScroll == null) return;
            double[] nat = rb.TableColNatural;
            double[] minW = rb.TableColMin;
            int cols = rb.TableColCount;
            if (nat == null || minW == null || cols == 0) return;

            double outerW = rb.TableOuter.ActualWidth;
            double borderW = rb.TableOuter.BorderThickness.Left + rb.TableOuter.BorderThickness.Right;
            double availW = outerW > borderW + 10.0 ? (outerW - borderW) : 0.0;

            if (!force && Math.Abs(availW - rb.TableLastAvailWidth) <= 0.5) return;
            rb.TableLastAvailWidth = availW;

            Grid grid = rb.TableGrid;
            ScrollViewer sv = rb.TableScroll;
            while (grid.ColumnDefinitions.Count < cols)
                grid.ColumnDefinitions.Add(new ColumnDefinition());

            // First frame before ActualWidth is known: proportional Star wrapping avoids clipping flashes.
            if (availW <= 10.0)
            {
                sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                grid.Width = double.NaN;
                for (int c = 0; c < cols; c++)
                    grid.ColumnDefinitions[c].Width = new GridLength(Math.Max(24.0, Math.Min(nat[c], 220.0)), GridUnitType.Star);
                return;
            }

            double sumNat = 0.0;
            double sumMin = 0.0;
            for (int c = 0; c < cols; c++)
            {
                sumNat += nat[c];
                sumMin += minW[c];
            }

            if (sumNat <= availW)
            {
                sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                grid.Width = double.NaN;
                for (int c = 0; c < cols; c++)
                    grid.ColumnDefinitions[c].Width = new GridLength(Math.Max(1.0, nat[c]), GridUnitType.Star);
                return;
            }

            if (sumMin <= availW)
            {
                // Distribute slack above each column's unbreakable-word floor using capped water-filling
                // so short columns stay compact and wide columns wrap cleanly with zero horizontal scroll.
                double[] alloc = new double[cols];
                bool[] pinned = new bool[cols];
                double remainingSlack = availW - sumMin;

                for (int c = 0; c < cols; c++)
                {
                    alloc[c] = minW[c];
                    if (nat[c] <= minW[c] + 0.01) pinned[c] = true;
                }

                for (int iter = 0; iter < cols && remainingSlack > 0.01; iter++)
                {
                    double weightSum = 0.0;
                    for (int c = 0; c < cols; c++)
                    {
                        if (!pinned[c])
                            weightSum += Math.Min(240.0, nat[c] - alloc[c]);
                    }
                    if (weightSum <= 0.01) break;

                    bool pinnedAny = false;
                    double used = 0.0;
                    for (int c = 0; c < cols; c++)
                    {
                        if (pinned[c]) continue;
                        double w = Math.Min(240.0, nat[c] - alloc[c]);
                        double add = remainingSlack * (w / weightSum);
                        double room = nat[c] - alloc[c];
                        if (add >= room - 0.01)
                        {
                            used += room;
                            alloc[c] = nat[c];
                            pinned[c] = true;
                            pinnedAny = true;
                        }
                    }

                    if (pinnedAny)
                    {
                        remainingSlack -= used;
                    }
                    else
                    {
                        for (int c = 0; c < cols; c++)
                        {
                            if (pinned[c]) continue;
                            double w = Math.Min(240.0, nat[c] - alloc[c]);
                            alloc[c] += remainingSlack * (w / weightSum);
                        }
                        remainingSlack = 0.0;
                        break;
                    }
                }

                sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                grid.Width = double.NaN;
                for (int c = 0; c < cols; c++)
                    grid.ColumnDefinitions[c].Width = new GridLength(Math.Max(1.0, alloc[c]), GridUnitType.Star);
                return;
            }

            // Genuinely too many wide columns for this viewport: preserve readable column widths
            // and expose the styled horizontal scrollbar.
            double totalPx = 0.0;
            for (int c = 0; c < cols; c++)
            {
                double colW = minW[c];
                grid.ColumnDefinitions[c].Width = new GridLength(colW, GridUnitType.Pixel);
                totalPx += colW;
            }
            grid.Width = totalPx;
            sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        }

        private static void UpdateTableClip(RenderedBlock rb)
        {
            if (rb == null || rb.TableOuter == null || rb.TableScroll == null) return;
            double bw = rb.TableOuter.BorderThickness.Left + rb.TableOuter.BorderThickness.Right;
            double bh = rb.TableOuter.BorderThickness.Top + rb.TableOuter.BorderThickness.Bottom;
            double w = rb.TableOuter.ActualWidth - bw;
            double h = rb.TableOuter.ActualHeight - bh;
            if (w <= 0 || h <= 0) return;
            if (Math.Abs(w - rb.TableLastClipW) <= 0.5 && Math.Abs(h - rb.TableLastClipH) <= 0.5) return;
            rb.TableLastClipW = w;
            rb.TableLastClipH = h;
            rb.TableScroll.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 5, 5);
        }

        private void PopulateInlines(InlineCollection inlines, string text, bool isStreaming, bool showCursor)
        {
            inlines.Clear();
            AddInlinesTo(inlines, text, _palette, isStreaming);
            if (showCursor) inlines.Add(MakeCursorRun(_palette));
        }

        private static Run MakeCursorRun(ThemePalette p)
        {
            return new Run("\u258D")
            {
                Foreground = p.Accent,
                FontWeight = FontWeights.Normal
            };
        }

        internal static void AddInlinesTo(InlineCollection inlines, string text, ThemePalette p, bool isStreaming)
        {
            List<MdInline> tokens = MarkdownParser.ParseInlines(text, isStreaming);
            EmitInlines(inlines, tokens, p, false, false);
        }

        private static void EmitInlines(InlineCollection target, List<MdInline> tokens, ThemePalette p, bool bold, bool italic)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                MdInline tok = tokens[i];
                switch (tok.Kind)
                {
                    case MdInlineKind.LineBreak:
                        target.Add(new LineBreak());
                        break;

                    case MdInlineKind.Code:
                    {
                        Run cr = new Run(tok.Text)
                        {
                            FontFamily = Themes.MonoFont(),
                            FontSize = 10.9,
                            Background = p.CodeBg,
                            Foreground = p.CodeInk
                        };
                        if (bold) cr.FontWeight = FontWeights.SemiBold;
                        if (italic) cr.FontStyle = FontStyles.Italic;
                        target.Add(cr);
                        break;
                    }

                    case MdInlineKind.Bold:
                    {
                        Span sp = new Span { FontWeight = FontWeights.SemiBold, Foreground = p.Ink };
                        if (italic) sp.FontStyle = FontStyles.Italic;
                        if (tok.Children != null) EmitInlines(sp.Inlines, tok.Children, p, true, italic);
                        else sp.Inlines.Add(new Run(tok.Text));
                        target.Add(sp);
                        break;
                    }

                    case MdInlineKind.Italic:
                    {
                        Span sp = new Span { FontStyle = FontStyles.Italic };
                        if (bold) { sp.FontWeight = FontWeights.SemiBold; sp.Foreground = p.Ink; }
                        if (tok.Children != null) EmitInlines(sp.Inlines, tok.Children, p, bold, true);
                        else sp.Inlines.Add(new Run(tok.Text));
                        target.Add(sp);
                        break;
                    }

                    case MdInlineKind.BoldItalic:
                    {
                        Span sp = new Span { FontWeight = FontWeights.SemiBold, FontStyle = FontStyles.Italic, Foreground = p.Ink };
                        if (tok.Children != null) EmitInlines(sp.Inlines, tok.Children, p, true, true);
                        else sp.Inlines.Add(new Run(tok.Text));
                        target.Add(sp);
                        break;
                    }

                    case MdInlineKind.Strike:
                    {
                        Span sp = new Span { TextDecorations = TextDecorations.Strikethrough, Foreground = p.Muted };
                        if (tok.Children != null) EmitInlines(sp.Inlines, tok.Children, p, bold, italic);
                        else sp.Inlines.Add(new Run(tok.Text));
                        target.Add(sp);
                        break;
                    }

                    case MdInlineKind.Link:
                    {
                        Hyperlink h = new Hyperlink();
                        h.Foreground = p.Accent;
                        h.TextDecorations = TextDecorations.Underline;
                        h.Cursor = Cursors.Hand;
                        h.ToolTip = tok.Url;
                        if (tok.IsImage)
                            h.Inlines.Add(new Run(string.IsNullOrEmpty(tok.Text) ? "Image" : ("[Image: " + tok.Text + "]")));
                        else if (tok.Children != null && tok.Children.Count > 0)
                            EmitInlines(h.Inlines, tok.Children, p, bold, italic);
                        else
                            h.Inlines.Add(new Run(tok.Text));

                        string safeUrl = tok.Url;
                        h.Click += delegate { MarkdownUrlSafety.OpenSafe(safeUrl); };
                        target.Add(h);
                        break;
                    }

                    case MdInlineKind.PartialLink:
                    {
                        // Streamed link label before closing ')' — clean accent hint, no broken URL noise!
                        Span sp = new Span { Foreground = p.Accent, TextDecorations = TextDecorations.Underline };
                        if (tok.IsImage)
                            sp.Inlines.Add(new Run(string.IsNullOrEmpty(tok.Text) ? "[Image]" : ("[Image: " + tok.Text + "]")));
                        else if (tok.Children != null && tok.Children.Count > 0)
                            EmitInlines(sp.Inlines, tok.Children, p, bold, italic);
                        else
                            sp.Inlines.Add(new Run(tok.Text));
                        target.Add(sp);
                        break;
                    }

                    default:
                        if (!string.IsNullOrEmpty(tok.Text))
                        {
                            Run r = new Run(tok.Text);
                            if (bold) r.FontWeight = FontWeights.SemiBold;
                            if (italic) r.FontStyle = FontStyles.Italic;
                            target.Add(r);
                        }
                        break;
                }
            }
        }
    }

    public static class MarkdownView
    {
        public static string StripMarkdown(string md)
        {
            if (string.IsNullOrEmpty(md)) return "";
            List<MdBlock> blocks = MarkdownParser.Parse(md, true);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < blocks.Count; i++)
            {
                MdBlock b = blocks[i];
                if (sb.Length > 0) sb.Append(' ');
                AppendBlockPlain(b, sb);
            }
            string s = sb.ToString().Replace('\r', ' ').Replace('\n', ' ');
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Trim();
        }

        private static void AppendBlockPlain(MdBlock b, StringBuilder sb)
        {
            if (b.Kind == MdBlockKind.CodeBlock)
            {
                sb.Append("[code]");
            }
            else if (b.Kind == MdBlockKind.HorizontalRule)
            {
                // skip
            }
            else if (b.Kind == MdBlockKind.Blockquote && b.Children != null)
            {
                for (int i = 0; i < b.Children.Count; i++)
                {
                    if (i > 0) sb.Append(' ');
                    AppendBlockPlain(b.Children[i], sb);
                }
            }
            else if (b.Kind == MdBlockKind.List && b.Items != null)
            {
                for (int i = 0; i < b.Items.Count; i++)
                {
                    if (i > 0) sb.Append(" \u00B7 ");
                    sb.Append(MarkdownParser.FlattenInlines(MarkdownParser.ParseInlines(b.Items[i].Content, true)));
                }
            }
            else if (b.Kind == MdBlockKind.Table && b.Rows != null && b.Rows.Count > 0)
            {
                sb.Append(string.Join(" | ", b.Rows[0]));
            }
            else
            {
                sb.Append(MarkdownParser.FlattenInlines(MarkdownParser.ParseInlines(b.Raw, true)));
            }
        }

        public static string ExtractPreviewMarkdown(string md, int maxLen)
        {
            if (string.IsNullOrEmpty(md)) return "";
            List<MdBlock> blocks = MarkdownParser.Parse(md, true);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < blocks.Count; i++)
            {
                MdBlock b = blocks[i];
                if (b.Kind == MdBlockKind.HorizontalRule) continue;
                if (sb.Length > 0) sb.Append(' ');
                if (b.Kind == MdBlockKind.CodeBlock)
                    sb.Append(string.IsNullOrEmpty(b.Lang) ? "`[code]`" : ("`[" + b.Lang + "]`"));
                else if (b.Kind == MdBlockKind.Blockquote && b.Children != null && b.Children.Count > 0)
                    sb.Append(b.Children[0].Raw.Replace('\n', ' '));
                else if (b.Kind == MdBlockKind.List && b.Items != null && b.Items.Count > 0)
                    sb.Append(b.Items[0].Content.Replace('\n', ' '));
                else if (b.Kind == MdBlockKind.Table && b.Rows != null && b.Rows.Count > 0)
                    sb.Append(string.Join(" | ", b.Rows[0]));
                else
                    sb.Append(b.Raw.Replace('\n', ' '));
                if (sb.Length >= maxLen + 24) break;
            }
            string s = sb.ToString().Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            if (s.Length > maxLen)
            {
                int cut = s.LastIndexOf(' ', Math.Max(0, maxLen - 1));
                if (cut < maxLen / 2) cut = maxLen - 1;
                s = s.Substring(0, Math.Max(0, cut)).TrimEnd() + "\u2026";
            }
            return s;
        }

        public static void PopulateInlinePreview(InlineCollection inlines, string markdownPreview, ThemePalette p)
        {
            inlines.Clear();
            if (string.IsNullOrEmpty(markdownPreview)) return;
            MarkdownStreamRenderer.AddInlinesTo(inlines, markdownPreview, p, true);
        }

        public static FlowDocument Render(string markdown, ThemePalette p)
        {
            MarkdownStreamRenderer renderer = new MarkdownStreamRenderer(p);
            renderer.Update(markdown, false, null);
            return renderer.Document;
        }
    }
}
