using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MtaDebugCompanionMcp.Common.Configuration;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Read-only resource validation, guarded restarts and ACL diagnostics.
/// Validation compiles Lua on the MTA server with loadstring(); it never runs
/// the resource's code. Restarts report load errors and can best-effort restore
/// the previous resource state, not the previous file contents.
/// </summary>
public sealed class ResourceSafetyService(
    MtaDebugService debug,
    LogWatcherService logs,
    MtaDebugCompanionOptions options)
{
    private const long MaxFileBytes = 256 * 1024;
    private const long MaxTotalBytes = 2 * 1024 * 1024;
    private const int MaxFiles = 200;

    // High-confidence MTA API side checks. This is intentionally a curated set:
    // a lint warning must be actionable, not a guess about shared APIs.
    private static readonly IReadOnlyDictionary<string, string> FunctionSides =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Client-only APIs.
            ["isMouseInPosition"] = "client",
            ["getCursorPosition"] = "client",
            ["getPedMoveState"] = "client",
            ["setPedControlState"] = "client",
            ["setPedAimTarget"] = "client",
            ["getCameraMatrix"] = "client",
            ["isLineOfSightClear"] = "client",
            ["getScreenFromWorldPosition"] = "client",
            ["simulateClick"] = "client",
            ["simulateMouseMove"] = "client",
            ["guiCreateWindow"] = "client",
            ["guiCreateButton"] = "client",
            ["guiCreateLabel"] = "client",
            ["guiCreateEdit"] = "client",
            ["guiCreateGridList"] = "client",
            ["guiCreateScrollPane"] = "client",
            ["guiCreateTabPanel"] = "client",
            ["guiCreateTab"] = "client",
            ["guiGetText"] = "client",
            ["guiSetText"] = "client",
            ["guiGetPosition"] = "client",
            ["guiGetSize"] = "client",
            ["guiSetEnabled"] = "client",
            ["guiGetEnabled"] = "client",
            ["guiSetVisible"] = "client",
            ["guiGetVisible"] = "client",
            ["guiSetAlpha"] = "client",
            ["guiGetAlpha"] = "client",
            ["guiSetFont"] = "client",
            ["guiGetFont"] = "client",
            ["guiSetProperty"] = "client",
            ["guiGetProperty"] = "client",
            ["guiScrollPaneSetVerticalScrollPosition"] = "client",
            ["guiScrollPaneGetVerticalScrollPosition"] = "client",
            ["dxDrawText"] = "client",
            ["dxDrawRectangle"] = "client",
            ["dxDrawImage"] = "client",
            ["dxDrawLine"] = "client",
            ["dxDrawLine3D"] = "client",
            ["dxDrawMaterialLine3D"] = "client",

            // Server-only APIs.
            ["getPlayerIP"] = "server",
            ["addAccount"] = "server",
            ["getAccount"] = "server",
            ["aclCreateGroup"] = "server",
            ["aclGroupAddObject"] = "server",
            ["aclGroupRemoveObject"] = "server",
            ["createPed"] = "server",
            ["createVehicle"] = "server",
            ["createObject"] = "server",
            ["createBlip"] = "server",
            ["createMarker"] = "server",
            ["createColShape"] = "server",
            ["createPickup"] = "server",
            ["givePlayerMoney"] = "server",
            ["takePlayerMoney"] = "server",
            ["setPlayerMoney"] = "server",
            ["setPlayerTeam"] = "server",
            ["createTeam"] = "server",
            ["getPlayerAccount"] = "server",
            ["logIn"] = "server",
            ["logOut"] = "server",
            ["kickPlayer"] = "server",
            ["banPlayer"] = "server",
            ["setPlayerName"] = "server"
        };

    // ----------------------------------------------------------- validation

    public async Task<string> ValidateResourceAsync(string? name, CancellationToken cancellationToken = default)
    {
        var location = LocateResource(name, out var requestedName);
        if (!location.Available)
        {
            return JsonToolOutput.Serialize(new
            {
                available = false,
                resource = requestedName,
                valid = (bool?)null,
                reason = location.Reason,
                resourcesRoot = location.ResourcesRoot,
                notes = location.Notes
            });
        }

        var parserAvailable = true;
        string? parserError = null;
        var checks = new List<object>();
        var checkedCount = 0;
        var failedCount = 0;
        var skippedCount = 0;
        long totalBytes = 0;

        foreach (var file in location.Files.Take(MaxFiles))
        {
            if (!file.Exists)
            {
                failedCount++;
                checks.Add(new
                {
                    file = file.RelativePath,
                    type = file.Type,
                    referenced = file.Referenced,
                    ok = false,
                    error = "file not found"
                });
                continue;
            }

            long length;
            try
            {
                length = new FileInfo(file.FullPath).Length;
            }
            catch (Exception ex)
            {
                skippedCount++;
                checks.Add(new
                {
                    file = file.RelativePath,
                    type = file.Type,
                    referenced = file.Referenced,
                    ok = (bool?)null,
                    skipped = true,
                    error = "could not stat file: " + ex.Message
                });
                continue;
            }

            if (length > MaxFileBytes || totalBytes + length > MaxTotalBytes)
            {
                skippedCount++;
                checks.Add(new
                {
                    file = file.RelativePath,
                    type = file.Type,
                    referenced = file.Referenced,
                    bytes = length,
                    ok = (bool?)null,
                    skipped = true,
                    error = length > MaxFileBytes
                        ? $"file is larger than the {MaxFileBytes / 1024} KiB validation limit"
                        : $"validation total would exceed the {MaxTotalBytes / (1024 * 1024)} MiB limit"
                });
                continue;
            }

            string source;
            try
            {
                source = await ReadLuaTextAsync(file.FullPath, cancellationToken);
            }
            catch (Exception ex)
            {
                skippedCount++;
                checks.Add(new
                {
                    file = file.RelativePath,
                    type = file.Type,
                    referenced = file.Referenced,
                    bytes = length,
                    ok = (bool?)null,
                    skipped = true,
                    error = "could not read file: " + ex.Message
                });
                continue;
            }

            totalBytes += length;
            var compile = await CompileAsync(source, "@/resources/" + file.RelativePath.Replace('\\', '/'), cancellationToken);
            if (compile is null)
            {
                parserAvailable = false;
                parserError = "the MTA server did not return a usable loadstring() result";
                break;
            }

            checkedCount++;
            if (!compile.Ok)
            {
                failedCount++;
            }

            checks.Add(new
            {
                file = file.RelativePath,
                type = file.Type,
                referenced = file.Referenced,
                bytes = length,
                ok = compile.Ok,
                error = compile.Ok ? null : compile.Error
            });
        }

        var extraFiles = Math.Max(0, location.Files.Count - MaxFiles);
        if (extraFiles > 0)
        {
            skippedCount += extraFiles;
            checks.Add(new
            {
                file = "(remaining files)",
                type = "limit",
                referenced = false,
                ok = (bool?)null,
                skipped = true,
                error = $"{extraFiles} file(s) were not checked because of the {MaxFiles}-file limit"
            });
        }

        var metaOk = location.MetaError is null;
        if (location.MetaError is not null)
        {
            failedCount++;
        }

        var complete = skippedCount == 0 && parserAvailable;
        var valid = complete && metaOk && failedCount == 0;

        return JsonToolOutput.Serialize(new
        {
            available = true,
            resource = location.ResourceName,
            path = location.ResourcePath,
            metaPath = location.MetaPath,
            metaParsed = metaOk,
            metaError = location.MetaError,
            parser = parserAvailable
                ? "MTA server-side loadstring() compile-only check; source is never executed"
                : "unavailable",
            parserAvailable,
            parserError,
            valid,
            complete,
            fileCount = location.Files.Count,
            checkedCount,
            failedCount,
            skippedCount,
            totalBytes,
            limits = new
            {
                maxFiles = MaxFiles,
                maxFileBytes = MaxFileBytes,
                maxTotalBytes = MaxTotalBytes
            },
            files = checks,
            notes = location.Notes
        });
    }

    public async Task<string> LintResourceAsync(string? name, CancellationToken cancellationToken = default)
    {
        var location = LocateResource(name, out var requestedName);
        if (!location.Available || location.ResourcePath is null)
        {
            return JsonToolOutput.Serialize(new
            {
                available = false,
                resource = requestedName,
                valid = (bool?)null,
                reason = location.Reason,
                resourcesRoot = location.ResourcesRoot,
                notes = location.Notes
            });
        }

        var validation = await ValidateResourceAsync(location.ResourceName, cancellationToken);
        JsonElement validationRoot;
        try
        {
            using var document = JsonDocument.Parse(validation);
            validationRoot = JsonToolOutput.Normalize(document.RootElement).Clone();
        }
        catch (JsonException)
        {
            return JsonToolOutput.Serialize(new
            {
                available = false,
                resource = location.ResourceName,
                valid = (bool?)null,
                reason = "validation returned a non-JSON response",
                validation
            });
        }

        var checks = new List<object>();
        var errors = 0;
        var warnings = 0;

        void AddCheck(string file, int? line, string rule, string severity, string message)
        {
            checks.Add(new { file, line, rule, severity, message });
            if (severity == "error")
            {
                errors++;
            }
            else
            {
                warnings++;
            }
        }

        // meta.xml: missing referenced files, duplicate entries, invalid script
        // types, and debug exports that should not ship in a production build.
        var metaPath = location.MetaPath;
        if (metaPath is not null && File.Exists(metaPath))
        {
            try
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using var reader = XmlReader.Create(metaPath, settings);
                var document = XDocument.Load(reader, LoadOptions.SetLineInfo);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var element in document.Descendants())
                {
                    var tag = element.Name.LocalName;
                    if (tag is not ("script" or "file"))
                    {
                        continue;
                    }

                    var source = ((string?)element.Attribute("src"))?.Trim();
                    if (string.IsNullOrWhiteSpace(source))
                    {
                        AddCheck("meta.xml", LineOf(element), "meta-missing-src", "error", $"<{tag}> is missing a src attribute.");
                        continue;
                    }

                    var normalized = source.Replace('\\', '/');
                    if (!seen.Add(normalized))
                    {
                        AddCheck("meta.xml", LineOf(element), "meta-duplicate-src", "warning", $"'{source}' is referenced more than once.");
                    }

                    var fullPath = Path.GetFullPath(Path.Combine(
                        location.ResourcePath,
                        source.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                    if (!IsWithinRoot(fullPath, location.ResourcePath))
                    {
                        AddCheck("meta.xml", LineOf(element), "meta-path-escape", "error", $"'{source}' escapes the resource directory.");
                    }
                    else if (!File.Exists(fullPath))
                    {
                        AddCheck("meta.xml", LineOf(element), "meta-missing-file", "error", $"Referenced file '{source}' does not exist.");
                    }

                    if (tag == "script")
                    {
                        var type = ((string?)element.Attribute("type"))?.Trim();
                        if (type is not null && type is not ("server" or "client" or "shared"))
                        {
                            AddCheck("meta.xml", LineOf(element), "meta-script-type", "error", $"Script '{source}' has unsupported type '{type}'.");
                        }
                    }
                }

                foreach (var export in document.Descendants().Where(e => e.Name.LocalName == "export"))
                {
                    var function = ((string?)export.Attribute("function"))?.Trim();
                    if (function is not null && function.StartsWith("debug", StringComparison.OrdinalIgnoreCase))
                    {
                        AddCheck("meta.xml", LineOf(export), "meta-debug-export", "warning", $"Debug export '{function}' is still present; remove it from public builds.");
                    }
                }
            }
            catch (Exception ex)
            {
                AddCheck("meta.xml", 1, "meta-parse", "error", "meta.xml could not be parsed: " + ex.Message);
            }
        }

        foreach (var file in location.Files.Where(f => f.Referenced && f.Type is "server" or "client"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!file.Exists || new FileInfo(file.FullPath).Length > MaxFileBytes)
            {
                continue;
            }

            string source;
            try
            {
                source = await ReadLuaTextAsync(file.FullPath, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AddCheck(file.RelativePath, 1, "file-read", "warning", "Could not read file: " + ex.Message);
                continue;
            }

            var clean = StripLuaNoise(source);
            var seenFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in Regex.Matches(clean, @"\b([A-Za-z_][A-Za-z0-9_]*)\s*\("))
            {
                var function = match.Groups[1].Value;
                if (!seenFunctions.Add(function) || !FunctionSides.TryGetValue(function, out var side))
                {
                    continue;
                }

                if (file.Type == "server" && side == "client")
                {
                    AddCheck(file.RelativePath, LineNumber(source, match.Index), "api-side", "error",
                        $"Client-only function '{function}' is called from a server script.");
                }
                else if (file.Type == "client" && side == "server")
                {
                    AddCheck(file.RelativePath, LineNumber(source, match.Index), "api-side", "error",
                        $"Server-only function '{function}' is called from a client script.");
                }
            }

            if (file.Type == "server" && Regex.IsMatch(clean, @"addEventHandler\s*\(\s*[""']onClient", RegexOptions.IgnoreCase))
            {
                AddCheck(file.RelativePath, 1, "api-side", "error", "Server script registers an onClient event.");
            }

            if (file.Type == "client" && Regex.IsMatch(clean, @"triggerClientEvent\s*\(", RegexOptions.IgnoreCase))
            {
                AddCheck(file.RelativePath, 1, "api-side", "warning", "Client script calls triggerClientEvent; check that this is intentional.");
            }
        }

        var validationValid = JsonToolOutput.GetBool(validationRoot, "valid") == true;
        var validationAvailable = JsonToolOutput.GetBool(validationRoot, "parserAvailable") == true;
        var valid = errors == 0 && (!validationAvailable || validationValid);
        return JsonToolOutput.Serialize(new
        {
            available = true,
            resource = location.ResourceName,
            path = location.ResourcePath,
            valid,
            errorCount = errors,
            warningCount = warnings,
            summary = $"{errors} error(s), {warnings} warning(s)",
            validation = new
            {
                available = validationAvailable,
                valid = validationValid,
                checkedCount = JsonToolOutput.GetInt(validationRoot, "checkedCount"),
                failedCount = JsonToolOutput.GetInt(validationRoot, "failedCount"),
                skippedCount = JsonToolOutput.GetInt(validationRoot, "skippedCount")
            },
            checks,
            notes = new[]
            {
                "Static checks are conservative. They do not replace runtime testing.",
                "Validation compiles Lua on the MTA server; lint adds meta and API-side checks."
            }
        });
    }

    private static int LineOf(XElement element) =>
        element is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : 1;

    private static int LineNumber(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < index && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static string StripLuaNoise(string source) =>
        Regex.Replace(
            source,
            @"(?s)--\[\[.*?\]\]|--[^\r\n]*|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'",
            " ");

    private async Task<CompileResult?> CompileAsync(string source, string chunkName, CancellationToken cancellationToken)
    {
        var lua = $$"""
            local function compile()
                local fn, err = loadstring({{MtaDebugService.LuaQuote(source)}}, {{MtaDebugService.LuaQuote(chunkName)}})
                return { ok = fn ~= nil, error = err }
            end
            local ok, result = pcall(compile)
            if not ok then
                return toJSON({ ok = false, error = tostring(result) })
            end
            return toJSON(result)
            """;

        var raw = await debug.QueryJsonAsync(lua, cancellationToken);
        if (JsonToolOutput.IsErrorText(raw))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = JsonToolOutput.Normalize(document.RootElement);
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("ok", out var okElement) ||
                okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }

            var error = root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String
                ? errorElement.GetString()
                : null;
            return new CompileResult(okElement.GetBoolean(), error);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record CompileResult(bool Ok, string? Error);

    // ------------------------------------------------------------ restart

    public async Task<string> RestartResourceSafeAsync(
        string? name,
        bool rollbackOnFailure = false,
        CancellationToken cancellationToken = default)
    {
        var requestedName = name?.Trim();
        if (string.IsNullOrWhiteSpace(requestedName))
        {
            return JsonToolOutput.Serialize(new { ok = false, stage = "preflight", reason = "resource name is required" });
        }

        var validation = await ValidateResourceAsync(requestedName, cancellationToken);
        JsonElement validationRoot;
        try
        {
            using var document = JsonDocument.Parse(validation);
            validationRoot = JsonToolOutput.Normalize(document.RootElement).Clone();
        }
        catch (JsonException)
        {
            return JsonToolOutput.Serialize(new
            {
                ok = false,
                stage = "validate",
                resource = requestedName,
                reason = "validation returned a non-JSON response",
                validation
            });
        }

        if (validationRoot.ValueKind != JsonValueKind.Object ||
            JsonToolOutput.GetBool(validationRoot, "available") != true)
        {
            return JsonToolOutput.Serialize(new
            {
                ok = false,
                stage = "validate",
                resource = requestedName,
                reason = JsonToolOutput.GetString(validationRoot, "reason") ?? "resource validation is unavailable",
                validation = validationRoot
            });
        }

        if (JsonToolOutput.GetBool(validationRoot, "valid") != true)
        {
            return JsonToolOutput.Serialize(new
            {
                ok = false,
                stage = "validate",
                resource = requestedName,
                reason = "validation did not pass" +
                    (JsonToolOutput.GetBool(validationRoot, "complete") == true ? "" : " (validation was incomplete)"),
                restarted = false,
                validation = validationRoot
            });
        }

        var before = await ReadStateAsync(requestedName, cancellationToken);
        if (before is null)
        {
            return JsonToolOutput.Serialize(new
            {
                ok = false,
                stage = "preflight",
                resource = requestedName,
                reason = "could not read the resource state; the MTA server may be unreachable"
            });
        }

        var since = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 2;
        var restartLua = $$"""
            local resource = getResourceFromName({{MtaDebugService.LuaQuote(requestedName)}})
            if not resource then
                return toJSON({ available = false, reason = "resource not found" })
            end
            local called, result, message = pcall(restartResource, resource)
            local failure = nil
            if getResourceLoadFailureReason then
                local ok, value = pcall(getResourceLoadFailureReason, resource)
                if ok then failure = value end
            end
            return toJSON({
                available = true,
                pcallOk = called,
                accepted = called and result ~= false,
                result = type(result) == "boolean" and result or tostring(result),
                error = (not called) and tostring(result)
                    or ((result == false) and (message and tostring(message) or "restartResource returned false") or nil),
                state = getResourceState(resource),
                failureReason = failure
            })
            """;

        var restartRaw = await debug.QueryJsonAsync(restartLua, cancellationToken);
        if (JsonToolOutput.IsErrorText(restartRaw))
        {
            return JsonToolOutput.Serialize(new
            {
                ok = false,
                stage = "restart",
                resource = requestedName,
                before,
                restarted = false,
                reason = restartRaw
            });
        }

        JsonElement restartRoot;
        try
        {
            using var document = JsonDocument.Parse(restartRaw);
            restartRoot = JsonToolOutput.Normalize(document.RootElement).Clone();
        }
        catch (JsonException)
        {
            return JsonToolOutput.Serialize(new
            {
                ok = false,
                stage = "restart",
                resource = requestedName,
                before,
                restarted = false,
                reason = "restart returned a non-JSON response",
                response = restartRaw
            });
        }

        if (JsonToolOutput.GetBool(restartRoot, "available") != true)
        {
            return JsonToolOutput.Serialize(new
            {
                ok = false,
                stage = "restart",
                resource = requestedName,
                before,
                restarted = false,
                reason = JsonToolOutput.GetString(restartRoot, "reason") ?? "resource not found"
            });
        }

        await Task.Delay(1400, cancellationToken);

        var after = await ReadStateAsync(requestedName, cancellationToken);
        var errorsRaw = await logs.GetResourceErrorsAsync(requestedName, 30, since, cancellationToken);
        JsonElement? errorsRoot = null;
        try
        {
            using var document = JsonDocument.Parse(errorsRaw);
            errorsRoot = JsonToolOutput.Normalize(document.RootElement).Clone();
        }
        catch (JsonException)
        {
            // Keep the raw error report below; it is still useful evidence.
        }

        var accepted = JsonToolOutput.GetBool(restartRoot, "accepted") == true;
        var finalState = after?.State ?? JsonToolOutput.GetString(restartRoot, "state");
        var failureReason = after?.FailureReason ?? JsonToolOutput.GetString(restartRoot, "failureReason");
        var errorCount = errorsRoot is { } er ? GetCount(er, "errors") : 0;
        var warningCount = errorsRoot is { } wr ? GetCount(wr, "warnings") : 0;
        var ok = accepted && after is { Exists: true } && finalState is not "failed" && failureReason is null;

        object? rollback = null;
        if (rollbackOnFailure && !ok)
        {
            rollback = await RestoreStateAsync(requestedName, before.State, cancellationToken);
        }

        return JsonToolOutput.Serialize(new
        {
            ok,
            stage = "restart",
            resource = requestedName,
            restarted = true,
            accepted,
            before,
            after,
            validation = new
            {
                valid = JsonToolOutput.GetBool(validationRoot, "valid"),
                checkedCount = JsonToolOutput.GetInt(validationRoot, "checkedCount"),
                failedCount = JsonToolOutput.GetInt(validationRoot, "failedCount"),
                skippedCount = JsonToolOutput.GetInt(validationRoot, "skippedCount")
            },
            load = new
            {
                state = finalState,
                failureReason,
                errorCount,
                warningCount
            },
            errors = errorsRoot,
            rollback,
            rollbackRequested = rollbackOnFailure,
            rollbackKind = "resource state only; file content is not versioned by this tool",
            notes = new[]
            {
                "Success means the restart was accepted and the resource did not report a load failure. Existing runtime errors/warnings are reported separately.",
                "Rollback restores the previous running/stopped state when possible; it does not undo file edits."
            }
        });
    }

    private async Task<ResourceState?> ReadStateAsync(string name, CancellationToken cancellationToken)
    {
        var lua = $$"""
            local resource = getResourceFromName({{MtaDebugService.LuaQuote(name)}})
            if not resource then
                return toJSON({ exists = false })
            end
            local failure = nil
            if getResourceLoadFailureReason then
                local ok, value = pcall(getResourceLoadFailureReason, resource)
                if ok then failure = value end
            end
            return toJSON({
                exists = true,
                state = getResourceState(resource),
                failureReason = failure
            })
            """;

        var raw = await debug.QueryJsonAsync(lua, cancellationToken);
        if (JsonToolOutput.IsErrorText(raw))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = JsonToolOutput.Normalize(document.RootElement);
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("exists", out var existsElement) ||
                existsElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }

            return new ResourceState(
                existsElement.GetBoolean(),
                JsonToolOutput.GetString(root, "state"),
                JsonToolOutput.GetString(root, "failureReason"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<object> RestoreStateAsync(string name, string? previousState, CancellationToken cancellationToken)
    {
        var action = previousState?.ToLowerInvariant() switch
        {
            "running" => "start",
            "loaded" => "start",
            "stopped" => "stop",
            _ => "start"
        };

        var lua = $$"""
            local resource = getResourceFromName({{MtaDebugService.LuaQuote(name)}})
            if not resource then
                return toJSON({ ok = false, reason = "resource not found" })
            end
            local action = {{MtaDebugService.LuaQuote(action)}}
            local called, result = pcall(action == "start" and startResource or stopResource, resource)
            return toJSON({
                ok = called and result ~= false,
                action = action,
                pcallOk = called,
                result = type(result) == "boolean" and result or tostring(result),
                state = getResourceState(resource)
            })
            """;

        var raw = await debug.QueryJsonAsync(lua, cancellationToken);
        if (JsonToolOutput.IsErrorText(raw))
        {
            return new { attempted = true, ok = false, action, previousState, error = raw };
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = JsonToolOutput.Normalize(document.RootElement);
            return new
            {
                attempted = true,
                ok = JsonToolOutput.GetBool(root, "ok") == true,
                action,
                previousState,
                result = root.TryGetProperty("result", out var resultElement) ? resultElement.Clone() : (JsonElement?)null,
                state = JsonToolOutput.GetString(root, "state")
            };
        }
        catch (JsonException)
        {
            return new { attempted = true, ok = false, action, previousState, error = "rollback returned non-JSON", response = raw };
        }
    }

    private sealed record ResourceState(bool Exists, string? State, string? FailureReason);

    // ---------------------------------------------------------------- ACL

    public Task<string> GetACLInfoAsync(string? subject, CancellationToken cancellationToken = default)
    {
        var normalized = string.IsNullOrWhiteSpace(subject) ? null : subject.Trim();
        if (normalized is { Length: > 200 })
        {
            return Task.FromResult(JsonToolOutput.Serialize(new
            {
                available = false,
                reason = "subject must be 200 characters or fewer"
            }));
        }

        var subjectLua = normalized is null ? "nil" : MtaDebugService.LuaQuote(normalized);
        return debug.QueryJsonAsync(GetAclInfoLua(subjectLua), cancellationToken);
    }

    private static string GetAclInfoLua(string subjectLua) => $$"""
        (function(subject)
            local function safe(fn, ...)
                if type(fn) ~= "function" then return nil end
                local ok, value = pcall(fn, ...)
                if not ok then return nil end
                return value
            end

            local groups = aclGroupList()
            local aclElements = aclList()
            if type(groups) ~= "table" or type(aclElements) ~= "table" then
                return toJSON({ available = false, reason = "ACL API is unavailable or denied for this resource" })
            end

            local function names(elements, nameFn)
                local output = {}
                for _, element in ipairs(elements or {}) do
                    local name = safe(nameFn, element)
                    if name then output[#output + 1] = name end
                end
                table.sort(output)
                return output
            end

            local function rightsOf(aclElementsForRights)
                local seen = {}
                local rights = {}
                for _, acl in ipairs(aclElementsForRights or {}) do
                    for _, right in ipairs(safe(aclListRights, acl) or {}) do
                        if not seen[right] then
                            seen[right] = true
                            rights[#rights + 1] = right
                        end
                    end
                end
                table.sort(rights)
                return rights
            end

            local function groupSummary(group)
                return {
                    name = safe(aclGroupGetName, group),
                    objects = names(safe(aclGroupListObjects, group), function(value) return value end),
                    acls = names(safe(aclGroupListACL, group), aclGetName),
                    rights = rightsOf(safe(aclGroupListACL, group) or {})
                }
            end

            if not subject or subject == "" then
                local groupRows = {}
                for _, group in ipairs(groups) do
                    groupRows[#groupRows + 1] = groupSummary(group)
                end
                table.sort(groupRows, function(a, b) return (a.name or "") < (b.name or "") end)

                local aclRows = {}
                for _, acl in ipairs(aclElements) do
                    aclRows[#aclRows + 1] = {
                        name = safe(aclGetName, acl),
                        rights = rightsOf({ acl })
                    }
                end
                table.sort(aclRows, function(a, b) return (a.name or "") < (b.name or "") end)

                return toJSON({
                    available = true,
                    subject = nil,
                    groupCount = #groupRows,
                    aclCount = #aclRows,
                    groups = groupRows,
                    acls = aclRows,
                    note = "Read-only ACL snapshot. Effective rights are the union of rights from ACLs attached to the subject's groups."
                })
            end

            local group = nil
            if string.sub(subject, 1, 6) == "group." then
                group = aclGetGroup(string.sub(subject, 7))
            else
                group = aclGetGroup(subject)
            end

            if group then
                return toJSON({
                    available = true,
                    subject = subject,
                    kind = "group",
                    found = true,
                    group = groupSummary(group),
                    note = "A group name may be supplied with or without the 'group.' prefix."
                })
            end

            local objectGroups = safe(aclObjectGetGroups, subject)
            if type(objectGroups) ~= "table" then
                objectGroups = {}
                for _, candidate in ipairs(groups) do
                    if safe(isObjectInACLGroup, subject, candidate) then
                        objectGroups[#objectGroups + 1] = candidate
                    end
                end
            end

            local rows = {}
            local allAcls = {}
            for _, objectGroup in ipairs(objectGroups) do
                rows[#rows + 1] = groupSummary(objectGroup)
                for _, acl in ipairs(safe(aclGroupListACL, objectGroup) or {}) do
                    allAcls[#allAcls + 1] = acl
                end
            end
            table.sort(rows, function(a, b) return (a.name or "") < (b.name or "") end)

            local kind = "object"
            if string.sub(subject, 1, 5) == "user." then
                kind = "user"
            elseif string.sub(subject, 1, 9) == "resource." then
                kind = "resource"
            end

            return toJSON({
                available = true,
                subject = subject,
                kind = kind,
                found = #rows > 0,
                groups = rows,
                rights = rightsOf(allAcls),
                note = "Objects are normally named user.<account> or resource.<resource>. No ACL changes are made."
            })
        end)({{subjectLua}})
        """;

    // ----------------------------------------------------------- file inspection

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lua", ".xml", ".json", ".txt", ".md", ".cfg", ".ini", ".yml", ".yaml",
        ".js", ".ts", ".html", ".css", ".cs", ".ps1", ".cmd", ".bat"
    };

    public Task<string> ListResourceFilesAsync(string name, CancellationToken cancellationToken = default)
    {
        var location = LocateResource(name, out var requestedName);
        if (!location.Available || location.ResourcePath is null)
        {
            return Task.FromResult(JsonToolOutput.Serialize(new
            {
                available = false,
                resource = requestedName,
                reason = location.Reason,
                resourcesRoot = location.ResourcesRoot,
                notes = location.Notes
            }));
        }

        try
        {
            var files = Directory.EnumerateFiles(location.ResourcePath, "*", SearchOption.AllDirectories)
                .Select(path => new FileInfo(path))
                .Where(file => file.Exists)
                .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
                .Take(500)
                .Select(file => new
                {
                    path = Path.GetRelativePath(location.ResourcePath, file.FullName).Replace('\\', '/'),
                    bytes = file.Length,
                    modifiedUtc = file.LastWriteTimeUtc
                })
                .ToList();

            return Task.FromResult(JsonToolOutput.Serialize(new
            {
                available = true,
                resource = location.ResourceName,
                root = location.ResourcePath,
                count = files.Count,
                truncated = files.Count >= 500,
                files
            }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(JsonToolOutput.Serialize(new
            {
                available = false,
                resource = requestedName,
                reason = "could not list resource files: " + ex.Message
            }));
        }
    }

    public async Task<string> ReadResourceFileAsync(
        string name,
        string path,
        int maxChars = 20000,
        CancellationToken cancellationToken = default)
    {
        var location = LocateResource(name, out var requestedName);
        if (!location.Available || location.ResourcePath is null)
        {
            return JsonToolOutput.Serialize(new
            {
                available = false,
                resource = requestedName,
                reason = location.Reason,
                resourcesRoot = location.ResourcesRoot,
                notes = location.Notes
            });
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return JsonToolOutput.Serialize(new { available = false, resource = requestedName, reason = "path is required" });
        }

        var relative = path.Trim().Replace('\\', '/');
        if (relative.StartsWith('/') || relative.Contains("..", StringComparison.Ordinal) ||
            relative.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return JsonToolOutput.Serialize(new { available = false, resource = requestedName, path, reason = "path must be relative and stay inside the resource" });
        }

        var fullPath = Path.GetFullPath(Path.Combine(location.ResourcePath, relative));
        if (!IsWithinRoot(fullPath, location.ResourcePath))
        {
            return JsonToolOutput.Serialize(new { available = false, resource = requestedName, path, reason = "path escapes the resource directory" });
        }

        if (!File.Exists(fullPath))
        {
            return JsonToolOutput.Serialize(new { available = false, resource = requestedName, path, reason = "file not found" });
        }

        if (!TextExtensions.Contains(Path.GetExtension(fullPath)))
        {
            return JsonToolOutput.Serialize(new { available = false, resource = requestedName, path, reason = "file type is not a supported text file" });
        }

        var info = new FileInfo(fullPath);
        if (info.Length > 1024 * 1024)
        {
            return JsonToolOutput.Serialize(new { available = false, resource = requestedName, path, bytes = info.Length, reason = "file is larger than the 1 MiB read limit" });
        }

        var limit = Math.Clamp(maxChars, 1, 200_000);
        var content = await File.ReadAllTextAsync(fullPath, cancellationToken);
        var truncated = content.Length > limit;
        return JsonToolOutput.Serialize(new
        {
            available = true,
            resource = location.ResourceName,
            path = relative,
            bytes = info.Length,
            chars = content.Length,
            truncated,
            content = truncated ? content[..limit] : content
        });
    }

    public async Task<string> SearchResourceFilesAsync(
        string name,
        string query,
        int maxResults = 50,
        bool caseSensitive = false,
        CancellationToken cancellationToken = default)
    {
        var location = LocateResource(name, out var requestedName);
        if (!location.Available || location.ResourcePath is null)
        {
            return JsonToolOutput.Serialize(new
            {
                available = false,
                resource = requestedName,
                reason = location.Reason,
                resourcesRoot = location.ResourcesRoot,
                notes = location.Notes
            });
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return JsonToolOutput.Serialize(new { available = false, resource = requestedName, reason = "query is required" });
        }

        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var limit = Math.Clamp(maxResults, 1, 200);
        var results = new List<object>();
        long totalBytes = 0;

        try
        {
            foreach (var fullPath in Directory.EnumerateFiles(location.ResourcePath, "*", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TextExtensions.Contains(Path.GetExtension(fullPath)))
                {
                    continue;
                }

                var info = new FileInfo(fullPath);
                if (!info.Exists || info.Length > MaxFileBytes || totalBytes + info.Length > MaxTotalBytes)
                {
                    continue;
                }

                totalBytes += info.Length;
                string text;
                try
                {
                    text = await File.ReadAllTextAsync(fullPath, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                var lineNumber = 0;
                foreach (var line in text.Split('\n'))
                {
                    lineNumber++;
                    if (line.IndexOf(query, comparison) < 0)
                    {
                        continue;
                    }

                    var preview = line.Trim();
                    if (preview.Length > 220)
                    {
                        preview = preview[..220] + "...";
                    }

                    results.Add(new
                    {
                        path = Path.GetRelativePath(location.ResourcePath, fullPath).Replace('\\', '/'),
                        line = lineNumber,
                        preview
                    });

                    if (results.Count >= limit)
                    {
                        return JsonToolOutput.Serialize(new
                        {
                            available = true,
                            resource = location.ResourceName,
                            query,
                            count = results.Count,
                            truncated = true,
                            results
                        });
                    }
                }
            }

            return JsonToolOutput.Serialize(new
            {
                available = true,
                resource = location.ResourceName,
                query,
                count = results.Count,
                truncated = false,
                results
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JsonToolOutput.Serialize(new
            {
                available = false,
                resource = requestedName,
                reason = "could not search resource files: " + ex.Message
            });
        }
    }

    // ----------------------------------------------------------- discovery

    private ResourceLocation LocateResource(string? name, out string? requestedName)
    {
        requestedName = name?.Trim();
        var notes = new List<string>();

        if (string.IsNullOrWhiteSpace(requestedName))
        {
            return ResourceLocation.Unavailable("resource name is required", null, notes);
        }

        if (requestedName is "." or ".." ||
            requestedName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            requestedName.Contains('/') ||
            requestedName.Contains('\\') ||
            requestedName.Contains("..", StringComparison.Ordinal))
        {
            return ResourceLocation.Unavailable("resource name contains invalid path characters", null, notes);
        }

        if (string.IsNullOrWhiteSpace(options.ServerLogPath))
        {
            return ResourceLocation.Unavailable(
                "serverLogPath is not configured; set serverLogPath so the resources directory can be located",
                null,
                notes);
        }

        string resourcesRoot;
        try
        {
            var logPath = Path.GetFullPath(options.ServerLogPath);
            var logDirectory = Path.GetDirectoryName(logPath);
            var deathmatchDirectory = logDirectory is null ? null : Path.GetDirectoryName(logDirectory);
            if (deathmatchDirectory is null)
            {
                return ResourceLocation.Unavailable("could not derive the MTA deathmatch directory from serverLogPath", null, notes);
            }
            resourcesRoot = Path.GetFullPath(Path.Combine(deathmatchDirectory, "resources"));
        }
        catch (Exception ex)
        {
            return ResourceLocation.Unavailable("could not resolve serverLogPath: " + ex.Message, null, notes);
        }

        if (!Directory.Exists(resourcesRoot))
        {
            return ResourceLocation.Unavailable("resources directory was not found", resourcesRoot, notes);
        }

        var resourcePath = Path.GetFullPath(Path.Combine(resourcesRoot, requestedName));
        if (!IsWithinRoot(resourcePath, resourcesRoot))
        {
            return ResourceLocation.Unavailable("resource path escapes the resources directory", resourcesRoot, notes);
        }

        if (!Directory.Exists(resourcePath))
        {
            return ResourceLocation.Unavailable($"resource directory '{requestedName}' was not found", resourcesRoot, notes);
        }

        var metaPath = Path.Combine(resourcePath, "meta.xml");
        string? metaError = null;
        var referenced = new Dictionary<string, ScriptReference>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(metaPath))
        {
            metaError = "meta.xml was not found";
        }
        else
        {
            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                using var reader = XmlReader.Create(metaPath, settings);
                var document = XDocument.Load(reader, LoadOptions.SetLineInfo);
                foreach (var element in document.Descendants().Where(e => e.Name.LocalName == "script"))
                {
                    var source = ((string?)element.Attribute("src"))?.Trim();
                    if (string.IsNullOrWhiteSpace(source))
                    {
                        continue;
                    }

                    if (!source.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                    {
                        notes.Add($"Skipped non-Lua script '{source}'.");
                        continue;
                    }

                    var fullPath = Path.GetFullPath(Path.Combine(
                        resourcePath,
                        source.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                    if (!IsWithinRoot(fullPath, resourcePath))
                    {
                        notes.Add($"Skipped out-of-resource script path '{source}'.");
                        continue;
                    }

                    var type = ((string?)element.Attribute("type"))?.Trim();
                    if (string.IsNullOrWhiteSpace(type))
                    {
                        type = "server";
                    }

                    var key = fullPath;
                    if (!referenced.ContainsKey(key))
                    {
                        referenced[key] = new ScriptReference(
                            Path.GetRelativePath(resourcePath, fullPath),
                            fullPath,
                            type,
                            true);
                    }
                }
            }
            catch (Exception ex)
            {
                metaError = "meta.xml could not be parsed: " + ex.Message;
            }
        }

        var files = new List<ScriptReference>();
        files.AddRange(referenced.Values);

        try
        {
            foreach (var path in Directory.EnumerateFiles(resourcePath, "*.lua", SearchOption.AllDirectories))
            {
                var fullPath = Path.GetFullPath(path);
                if (referenced.ContainsKey(fullPath))
                {
                    continue;
                }

                files.Add(new ScriptReference(
                    Path.GetRelativePath(resourcePath, fullPath),
                    fullPath,
                    "unreferenced",
                    false));
            }
        }
        catch (Exception ex)
        {
            notes.Add("Could not enumerate all Lua files: " + ex.Message);
        }

        if (files.Count == 0)
        {
            notes.Add("No Lua files were found in the resource.");
        }

        files.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));

        return new ResourceLocation(
            true,
            null,
            requestedName,
            resourcePath,
            metaPath,
            metaError,
            files,
            resourcesRoot,
            notes);
    }

    private static bool IsWithinRoot(string candidate, string root)
    {
        try
        {
            var resolvedRoot = ResolveRealPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var resolvedCandidate = ResolveRealPath(candidate).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return string.Equals(resolvedCandidate, resolvedRoot, StringComparison.OrdinalIgnoreCase) ||
                   resolvedCandidate.StartsWith(resolvedRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveRealPath(string path)
    {
        var full = Path.GetFullPath(path);

        if (File.Exists(full))
        {
            var link = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true);
            return link is null ? full : Path.GetFullPath(link.FullName);
        }

        var directory = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
        if (directory is not null)
        {
            var link = new DirectoryInfo(directory).ResolveLinkTarget(returnFinalTarget: true);
            if (link is not null)
            {
                return Path.GetFullPath(Path.Combine(link.FullName, Path.GetFileName(full)));
            }
        }

        return full;
    }

    private static int GetCount(JsonElement root, string property) =>
        root.TryGetProperty("counts", out var counts)
            ? JsonToolOutput.GetInt(counts, property) ?? 0
            : 0;

    private static async Task<string> ReadLuaTextAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private sealed record ScriptReference(string RelativePath, string FullPath, string Type, bool Referenced)
    {
        public bool Exists => File.Exists(FullPath);
    }

    private sealed record ResourceLocation(
        bool Available,
        string? Reason,
        string? ResourceName,
        string? ResourcePath,
        string? MetaPath,
        string? MetaError,
        List<ScriptReference> Files,
        string? ResourcesRoot,
        List<string> Notes)
    {
        public static ResourceLocation Unavailable(string reason, string? resourcesRoot, List<string> notes) =>
            new(false, reason, null, null, null, null, [], resourcesRoot, notes);
    }
}
