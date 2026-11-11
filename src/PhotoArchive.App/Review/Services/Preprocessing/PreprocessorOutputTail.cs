using System.Text;

namespace PhotoArchive.App.Review;

internal sealed class PreprocessorOutputTail(Action<string>? reportProgress = null)
{
    private const int MaxLines = 20;
    private const int MaxLineLength = 2048;
    private readonly Queue<string> lines = new(MaxLines);
    private string? lastProgress;

    public async Task ReadAsync(TextReader reader, CancellationToken cancellationToken)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        var truncated = false;
        int length;
        while ((length = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            for (var index = 0; index < length; index++)
            {
                var character = buffer[index];
                if (character == '\n')
                {
                    Capture(line, truncated);
                    line.Clear();
                    truncated = false;
                }
                else if (line.Length < MaxLineLength)
                {
                    line.Append(character);
                }
                else
                {
                    truncated = true;
                }
            }
        }

        Capture(line, truncated);
    }

    public string Format(string heading)
    {
        lock (lines)
        {
            var output = new StringBuilder();
            if (lines.Count != 0)
            {
                output.AppendLine().AppendLine(heading).AppendJoin(Environment.NewLine, lines);
            }

            if (lastProgress is not null)
            {
                output.AppendLine().AppendLine("Last progress:").Append(lastProgress);
            }

            return output.ToString();
        }
    }

    private void Capture(StringBuilder line, bool truncated)
    {
        var text = line.ToString().TrimEnd('\r');
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (truncated)
        {
            text += " [truncated]";
        }

        if (reportProgress is not null && text.StartsWith("PROGRESS|", StringComparison.Ordinal))
        {
            lock (lines)
            {
                lastProgress = text;
            }

            reportProgress(text);
            return;
        }

        lock (lines)
        {
            if (lines.Count == MaxLines)
            {
                lines.Dequeue();
            }

            lines.Enqueue(text);
        }
    }
}
