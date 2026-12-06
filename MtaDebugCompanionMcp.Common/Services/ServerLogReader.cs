using System.Text;
using MtaDebugCompanionMcp.Common.Configuration;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Reads the tail of the MTA server's text log. The file is opened with
/// <see cref="FileShare.ReadWrite"/> so the running server can keep writing.
/// </summary>
public sealed class ServerLogReader(MtaDebugCompanionOptions options)
{
    private const int MaxTailBytes = 2 * 1024 * 1024;

    public string ReadTail(int lines)
    {
        lines = Math.Clamp(lines, 1, 2000);

        var path = options.ServerLogPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Error: 'serverLogPath' is not configured. Set it to the absolute path of the MTA " +
                   "server.log file in appsettings.local.json (for example " +
                   "\"serverLogPath\": \"C:\\\\MTA Server\\\\mods\\\\deathmatch\\\\logs\\\\server.log\").";
        }

        if (!File.Exists(path))
        {
            return $"Error: server log not found at '{path}'. Check 'serverLogPath' in appsettings.local.json.";
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 64 * 1024,
                FileOptions.SequentialScan);

            var length = stream.Length;
            if (length == 0)
            {
                return "(server.log is empty)";
            }

            var take = (int)Math.Min(length, MaxTailBytes);
            stream.Seek(length - take, SeekOrigin.Begin);

            var buffer = new byte[take];
            stream.ReadExactly(buffer);

            // If we started mid-file, drop the partial first line.
            var text = Encoding.UTF8.GetString(buffer);
            if (take < length)
            {
                var newline = text.IndexOf('\n');
                if (newline >= 0)
                {
                    text = text[(newline + 1)..];
                }
            }

            var allLines = text.Replace("\r\n", "\n").Split('\n');
            var count = allLines.Length;
            if (count > 0 && allLines[^1].Length == 0)
            {
                count--;
            }

            if (count == 0)
            {
                return "(server.log is empty)";
            }

            var start = Math.Max(0, count - lines);
            var builder = new StringBuilder();
            for (var i = start; i < count; i++)
            {
                if (builder.Length > 0)
                {
                    builder.AppendLine();
                }

                builder.Append(allLines[i]);
            }

            return RedactApiKey(builder.ToString());
        }
        catch (IOException ex)
        {
            return $"Error: could not read server log '{path}': {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            return $"Error: access denied reading server log '{path}': {ex.Message}";
        }
    }

    /// <summary>
    /// A generated debugCompanion key can end up in server.log (for example via
    /// the resource's /generatekey command). Never echo it back through a tool.
    /// </summary>
    private string RedactApiKey(string text)
    {
        var key = options.ApiKey;
        if (string.IsNullOrEmpty(key) || key == "default" || key.Length < 8)
        {
            return text;
        }

        return text.Replace(key, "<redacted-api-key>", StringComparison.Ordinal);
    }
}
