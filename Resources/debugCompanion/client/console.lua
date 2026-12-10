-- Keep a small client-side console/debug ring buffer that the MCP can read.
-- This resource is tooling, not part of any game resource.
local MAX_LINES = 200
local lines = {}

local function addLine(message, level, file, line)
    local entry = {
        message = tostring(message or ""),
        level = tonumber(level) or 0,
        file = file and tostring(file) or nil,
        line = tonumber(line) or nil,
        time = getTickCount()
    }
    lines[#lines + 1] = entry
    if #lines > MAX_LINES then
        table.remove(lines, 1)
    end
    setElementData(localPlayer, "debugCompanion:console", lines, false)
end

addEventHandler("onClientDebugMessage", root, addLine)

function getClientConsole(limit)
    limit = math.max(1, math.min(MAX_LINES, tonumber(limit) or 50))
    local result = {}
    local first = math.max(1, #lines - limit + 1)
    for i = first, #lines do
        result[#result + 1] = lines[i]
    end
    return result
end

function clearClientConsole()
    lines = {}
    setElementData(localPlayer, "debugCompanion:console", lines, false)
    return true
end
