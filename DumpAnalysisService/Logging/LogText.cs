using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace DumpAnalysisService.Logging;

/// <summary>Text as it is written to a line-based log: control characters and Unicode line breaks become \uXXXX.</summary>
public static partial class LogText
{
    private const char LineSeparator = '\u2028';
    private const char ParagraphSeparator = '\u2029';

    /// <summary>
    /// A line break that <see cref="Exception.ToString"/> itself writes: before a stack frame, an inner
    /// exception, an end-of-trace marker or the file name of a <see cref="FileNotFoundException"/>, and
    /// the blank line after each inner exception of an <see cref="AggregateException"/>.
    /// </summary>
    [GeneratedRegex(@"(?>\r\n|\r|\n)(?= {0,3}(?:at |---> |--- )|File name: '|[\r\n]|\z)", RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionLineBreak();

    /// <summary>The text on one line, without control characters.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Escape(string? text)
    {
        if (text is null || !text.Any(_IsEscaped))
            return text;

        var escaped = new StringBuilder(text.Length + 16);
        foreach (var character in text)
        {
            if (_IsEscaped(character))
                escaped.Append($@"\u{(int)character:X4}");
            else
                escaped.Append(character);
        }

        return escaped.ToString();
    }

    /// <summary>
    /// The text of an exception: the lines of its stack trace stay lines, every other line break
    /// (one inside a message, for example) is escaped.
    /// </summary>
    public static string EscapeException(string text) =>
        string.Join(Environment.NewLine, ExceptionLineBreak().Split(text).Select(Escape));

    private static bool _IsEscaped(char character) =>
        char.IsControl(character) || character is LineSeparator or ParagraphSeparator;
}
