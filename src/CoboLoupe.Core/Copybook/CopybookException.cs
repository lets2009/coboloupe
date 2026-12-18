using System;

namespace CoboLoupe.Core.Copybook
{
    /// <summary>コピー句を解釈できないときの例外。メッセージは利用者にそのまま見せる日本語。</summary>
    public sealed class CopybookException : Exception
    {
        public string SourceName { get; }
        public int Line { get; }

        public CopybookException(string sourceName, int line, string reason)
            : base(line > 0 ? $"{sourceName} {line} 行目: {reason}" : $"{sourceName}: {reason}")
        {
            SourceName = sourceName;
            Line = line;
        }
    }
}
