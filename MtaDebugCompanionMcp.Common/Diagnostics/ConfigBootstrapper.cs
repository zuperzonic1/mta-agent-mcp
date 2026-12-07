using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Security;

namespace MtaDebugCompanionMcp.Common.Diagnostics;

/// <summary>
/// Implements <c>--init-config</c>: detect an MTA server installation, read its
/// HTTP port and debugCompanion key where possible, and write appsettings.local.json.
/// </summary>
public sealed partial class ConfigBootstrapper(
    MtaDebugCompanionOptions options,
    ILogger<ConfigBootstrapper> logger)
{
    private sealed record DetectionResult(
        string? ServerRoot,
        string? ResourcePath,
        string? ServerLogPath,
        int HttpPort,
        string? ApiKey,
        IReadOnlyList<string> Warnings);

    public async Task<int> InitAsync(
        string? serverPath,
        string? outputPath,
        bool force,
        CancellationToken cancellationToken = default)
    {
        var output = ResolveOutputPath(outputPath);
        if (File.Exists(output) && !force)
        {
            Console.WriteLine($"Refusing to overwrite existing config: {output}");
            Console.WriteLine("Pass --force to replace it.");
            return 2;
        }

        var detected = Detect(serverPath);
        var configuredKey = options.ApiKey?.Trim();
        var apiKey = !string.IsNullOrWhiteSpace(detected.ApiKey)
            ? detected.ApiKey!
            : (SecretRedactor.IsRealApiKey(configuredKey) ? configuredKey! : "default");

        var payload = new
        {
            serverHost = $"http://127.0.0.1:{detected.HttpPort}",
            apiKey,
            serverLogPath = detected.ServerLogPath ?? string.Empty,
            requestTimeoutSeconds = options.RequestTimeoutSeconds,
            readOnly = options.ReadOnly,
            requireConfirmation = options.RequireConfirmation,
            toolPermissions = options.ToolPermissions ?? string.Empty,
            auditLogPath = "logs/mcp-audit.jsonl",
            auditLogDisabled = false,
            auditMaxArgumentLength = options.AuditMaxArgumentLength,
        };

        try
        {
            var directory = Path.GetDirectoryName(output);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            var temporary = output + ".tmp";
            await File.WriteAllTextAsync(temporary, json + Environment.NewLine, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, output, overwrite: true);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not write {Output}.", output);
            Console.WriteLine($"Error: could not write {output}: {exception.Message}");
            return 1;
        }

        Console.WriteLine($"Wrote {output}");
        Console.WriteLine($"  serverRoot: {detected.ServerRoot ?? "(not detected)"}");
        Console.WriteLine($"  serverHost: http://127.0.0.1:{detected.HttpPort}");
        Console.WriteLine($"  serverLogPath: {detected.ServerLogPath ?? "(not detected)"}");
        Console.WriteLine($"  apiKey: {(SecretRedactor.IsRealApiKey(apiKey) ? "<redacted>" : "default (placeholder)")}");
        if (detected.Warnings.Count > 0)
        {
            Console.WriteLine("Warnings:");
            foreach (var warning in detected.Warnings)
            {
                Console.WriteLine($"  - {warning}");
            }
        }

        if (!SecretRedactor.IsRealApiKey(apiKey))
        {
            Console.WriteLine("Set a real key in the generated file. Run /generatekey in the MTA server console if needed.");
        }

        return 0;
    }

    private DetectionResult Detect(string? serverPath)
    {
        var warnings = new List<string>();
        var candidates = new List<string>();

        void AddCandidate(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(path.Trim());
                if (!candidates.Contains(full, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(full);
                }
            }
            catch
            {
                // Ignore malformed paths.
            }
        }

        AddCandidate(serverPath);
        AddCandidate(Environment.GetEnvironmentVariable("MTA_SERVER_PATH"));
        AddCandidate(Directory.GetCurrentDirectory());
        AddCandidate(AppContext.BaseDirectory);
        foreach (var known in KnownServerPaths())
        {
            AddCandidate(known);
        }

        string? root = null;
        foreach (var candidate in candidates)
        {
            root = FindServerRoot(candidate);
            if (root is not null)
            {
                break;
            }
        }

        if (root is null)
        {
            warnings.Add("Could not find an MTA server root. Pass --server-path <folder containing mtaserver.conf>.");
            return new DetectionResult(
                ServerRoot: null,
                ResourcePath: null,
                ServerLogPath: null,
                HttpPort: options.ServerHost is not null &&
                          Uri.TryCreate(options.ServerHost, UriKind.Absolute, out var uri) &&
                          uri.Port > 0
                    ? uri.Port
                    : 22005,
                ApiKey: ReadApiKeyFromKnownResource(candidates, warnings),
                Warnings: warnings);
        }

        var resourcePath = FindDebugCompanionResource(root);
        if (resourcePath is null)
        {
            warnings.Add($"debugCompanion was not found under {Path.Combine(root, "mods", "deathmatch", "resources")}.");
        }

        var logPath = Path.Combine(root, "mods", "deathmatch", "logs", "server.log");
        if (!File.Exists(logPath))
        {
            warnings.Add($"server.log was not found at {logPath}.");
        }

        var apiKey = resourcePath is null ? null : ReadApiKeyFromResource(resourcePath, warnings);
        var httpPort = ReadHttpPort(root, warnings);

        return new DetectionResult(
            ServerRoot: root,
            ResourcePath: resourcePath,
            ServerLogPath: logPath,
            HttpPort: httpPort,
            ApiKey: apiKey,
            Warnings: warnings);
    }

    private static string? ReadApiKeyFromResource(string resourcePath, List<string> warnings)
    {
        // MTA stores values written with set("@apiKey", ...) in settings.xml.
        var settingsPath = Path.Combine(resourcePath, "settings.xml");
        if (File.Exists(settingsPath))
        {
            var key = ReadApiKey(settingsPath, warnings, "settings.xml");
            if (!string.IsNullOrWhiteSpace(key))
            {
                return key;
            }
        }

        return ReadApiKey(Path.Combine(resourcePath, "meta.xml"), warnings, "meta.xml");
    }

    private static string? ReadApiKeyFromKnownResource(IEnumerable<string> candidates, List<string> warnings)
    {
        foreach (var candidate in candidates)
        {
            var root = FindServerRoot(candidate);
            if (root is null)
            {
                continue;
            }

            var resource = FindDebugCompanionResource(root);
            if (resource is not null)
            {
                return ReadApiKeyFromResource(resource, warnings);
            }
        }

        return null;
    }

    private static string ResolveOutputPath(string? outputPath)
    {
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            return Path.GetFullPath(outputPath.Trim(), Directory.GetCurrentDirectory());
        }

        var current = Directory.GetCurrentDirectory();
        var project = Path.Combine(current, "MtaDebugCompanionMcp.Http");
        if (File.Exists(Path.Combine(project, "MtaDebugCompanionMcp.Http.csproj")))
        {
            return Path.Combine(project, "appsettings.local.json");
        }

        if (string.Equals(Path.GetFileName(current), "MtaDebugCompanionMcp.Http", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(current, "appsettings.local.json");
        }

        return Path.Combine(current, "appsettings.local.json");
    }

    private static string? FindServerRoot(string start)
    {
        string full;
        try
        {
            full = Path.GetFullPath(start);
            if (File.Exists(full))
            {
                full = Path.GetDirectoryName(full) ?? full;
            }
        }
        catch
        {
            return null;
        }

        var current = new DirectoryInfo(full);
        for (var depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
        {
            if (IsServerRoot(current.FullName))
            {
                return current.FullName;
            }

            foreach (var child in SafeDirectories(current.FullName).Take(30))
            {
                if (IsServerRoot(child))
                {
                    return child;
                }
            }
        }

        return null;
    }

    private static bool IsServerRoot(string directory) =>
        Directory.Exists(Path.Combine(directory, "mods", "deathmatch", "resources")) ||
        File.Exists(Path.Combine(directory, "mtaserver.conf"));

    private static IEnumerable<string> SafeDirectories(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory);
        }
        catch
        {
            return [];
        }
    }

    private static string? FindDebugCompanionResource(string root)
    {
        var resources = Path.Combine(root, "mods", "deathmatch", "resources");
        if (!Directory.Exists(resources))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateDirectories(resources)
                .FirstOrDefault(path =>
                    string.Equals(Path.GetFileName(path), "debugCompanion", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadApiKey(string metaPath, List<string> warnings, string label = "meta.xml")
    {
        try
        {
            if (!File.Exists(metaPath))
            {
                warnings.Add($"debugCompanion {label} was not found at {metaPath}.");
                return null;
            }

            var document = XDocument.Load(metaPath);
            foreach (var setting in document.Descendants("setting"))
            {
                var name = (string?)setting.Attribute("name");
                if (!string.Equals(name, "@apiKey", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(name, "apiKey", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = (string?)setting.Attribute("value") ?? setting.Value.Trim();
                if (string.IsNullOrWhiteSpace(value))
                {
                    warnings.Add($"debugCompanion {label} has an empty apiKey setting.");
                    return null;
                }

                if (!SecretRedactor.IsRealApiKey(value))
                {
                    warnings.Add("debugCompanion is using the default apiKey; generate one with /generatekey in the server console.");
                }

                return value;
            }

            warnings.Add($"No apiKey setting was found in debugCompanion {label}.");
            return null;
        }
        catch (Exception exception)
        {
            warnings.Add($"Could not read {metaPath}: {exception.Message}");
            return null;
        }
    }

    private static int ReadHttpPort(string root, List<string> warnings)
    {
        var configCandidates = new[]
        {
            Path.Combine(root, "mtaserver.conf"),
            Path.Combine(root, "mods", "deathmatch", "mtaserver.conf"),
            Path.Combine(root, "server.conf"),
        };

        foreach (var candidate in configCandidates)
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var text = File.ReadAllText(candidate);
                var match = HttpPortPattern().Match(text);
                if (match.Success && int.TryParse(match.Groups["port"].Value, out var port) && port is > 0 and <= 65535)
                {
                    return port;
                }

                warnings.Add($"No httpport was found in {candidate}; using 22005.");
            }
            catch (Exception exception)
            {
                warnings.Add($"Could not read {candidate}: {exception.Message}");
            }
        }

        warnings.Add("MTA server configuration was not found; assuming HTTP port 22005.");
        return 22005;
    }

    private static IEnumerable<string> KnownServerPaths()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        yield return Path.Combine(programFiles, "MTA San Andreas 1.6", "server");
        yield return Path.Combine(programFiles, "MTA San Andreas 1.6");
        yield return Path.Combine(programFilesX86, "MTA San Andreas 1.6", "server");
        yield return Path.Combine(programFilesX86, "MTA San Andreas 1.6");
        yield return Path.Combine(userProfile, "MTA San Andreas 1.6", "server");
        yield return Path.Combine(userProfile, "Desktop", "MTA Server");
        yield return @"C:\MTA Server";
        yield return @"D:\MTA Server";
        yield return @"C:\MTA\server";
    }

    [GeneratedRegex(@"(?is)<httpport[^>]*>\s*(?<port>\d{2,5})|httpport\s*=\s*[""']?(?<port>\d{2,5})")]
    private static partial Regex HttpPortPattern();
}
