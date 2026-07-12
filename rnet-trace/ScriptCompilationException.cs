using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Scripting;

namespace RemotenetTrace
{
    /// <summary>
    /// Exception thrown when a handler script fails to compile.
    /// Provides a user-friendly error message showing the exact line with the error
    /// and tildas (~~~) under the relevant portion, adjusted for the usings that are
    /// prepended before compilation.
    /// Uses SourceSpan character offsets to reliably map errors back to the user's script,
    /// avoiding fragile line-counting that can break on mixed line endings.
    /// </summary>
    public class ScriptCompilationException : Exception
    {
        public string OriginalScript { get; }
        public int UsingsLength { get; }
        public IReadOnlyList<Diagnostic> Diagnostics { get; }

        public ScriptCompilationException(string message, string originalScript, int usingsLength,
            IReadOnlyList<Diagnostic> diagnostics, Exception innerException)
            : base(message, innerException)
        {
            OriginalScript = originalScript;
            UsingsLength = usingsLength;
            Diagnostics = diagnostics;
        }

        public static ScriptCompilationException FromCompilationError(
            CompilationErrorException cee, string originalScript, string finalScript, int usingsLength)
        {
            List<Diagnostic> diagnostics = cee.Diagnostics.ToList();
            string message = FormatErrorMessage(diagnostics, originalScript, finalScript, usingsLength);
            return new ScriptCompilationException(message, originalScript, usingsLength, diagnostics, cee);
        }

        private static string FormatErrorMessage(IReadOnlyList<Diagnostic> diagnostics, string originalScript, string finalScript, int usingsLength)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Compilation error(s) in handler script:");
            sb.AppendLine();

            // Roslyn normalizes \r\n to \n internally before computing SourceSpan offsets.
            // We must work entirely in normalized space to correctly map offsets.
            string normalizedOriginal = originalScript.Replace("\r\n", "\n");
            string normalizedFinal = finalScript.Replace("\r\n", "\n");
            string[] normalizedLines = normalizedOriginal.Split('\n');

            // Recompute usings length in normalized space
            string normalizedUsings = "using System.Drawing;\n" +
                                      "using System.Linq;\n" +
                                      "using System;\n" +
                                      "using Pastel;\n" +
                                      "using Color = System.Drawing.Color;\n\n";
            int normalizedUsingsLength = normalizedUsings.Length;

            foreach (Diagnostic diag in diagnostics)
            {
                if (diag.Severity != DiagnosticSeverity.Error)
                    continue;

                if (!diag.Location.IsInSource)
                {
                    sb.AppendLine($"  {diag.Id}: {diag.GetMessage()}");
                    sb.AppendLine();
                    continue;
                }

                // SourceSpan.Start is the character offset into the normalized final script
                int errorOffset = diag.Location.SourceSpan.Start;

                if (errorOffset < normalizedUsingsLength)
                {
                    // Error is in the injected usings section
                    FileLinePositionSpan lineSpan = diag.Location.GetLineSpan();
                    int finalScriptLine = lineSpan.StartLinePosition.Line;
                    sb.AppendLine($"  {diag.Id}: {diag.GetMessage()}");
                    sb.AppendLine($"  --> (in injected usings section, line {finalScriptLine + 1})");
                    sb.AppendLine();
                    continue;
                }

                // Error is in the user's original script (normalized space)
                int userOffset = errorOffset - normalizedUsingsLength;

                // Find which normalized line this offset falls on
                int originalLineIdx = 0;
                int runningOffset = 0;
                for (int i = 0; i < normalizedLines.Length; i++)
                {
                    // +1 for the \n that was removed when splitting (unless it's the last line)
                    int lineLen = normalizedLines[i].Length + (i < normalizedLines.Length - 1 ? 1 : 0);
                    if (userOffset < runningOffset + lineLen)
                    {
                        originalLineIdx = i;
                        break;
                    }
                    runningOffset += lineLen;
                }

                // Clamp
                if (originalLineIdx >= normalizedLines.Length)
                    originalLineIdx = normalizedLines.Length - 1;

                int column = userOffset - runningOffset;
                string lineContent = normalizedLines[originalLineIdx];
                int displayLineNumber = originalLineIdx + 1;

                sb.AppendLine($"  {diag.Id}: {diag.GetMessage()}");
                sb.AppendLine($"  --> Line {displayLineNumber} (column {column + 1})");
                sb.AppendLine($"   |");
                sb.AppendLine($"  {displayLineNumber} | {lineContent}");

                // Generate tildas (~~~) under the relevant portion
                int startCol = Math.Min(column, lineContent.Length);

                int endCol;
                FileLinePositionSpan flps = diag.Location.GetLineSpan();
                if (flps.EndLinePosition.Line == flps.StartLinePosition.Line)
                {
                    // Single-line span - use the span length from the diagnostic
                    int spanLength = diag.Location.SourceSpan.Length;
                    endCol = Math.Min(startCol + spanLength, lineContent.Length);
                }
                else
                {
                    // Multi-line span - underline from column to end of line
                    endCol = lineContent.Length;
                }

                int tildeLength = Math.Max(1, endCol - startCol);

                sb.Append("   | ");
                sb.Append(new string(' ', startCol));
                sb.AppendLine(new string('~', tildeLength));
                sb.AppendLine();
            }

            return sb.ToString().TrimEnd();
        }
    }
}